using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Trunk.Tests.Infrastructure;

namespace Trunk.Tests.Integration;

public sealed class UploadTests(SeededTrunkFactory factory) : IClassFixture<SeededTrunkFactory>
{
    private static byte[] RandomBytes(int length)
    {
        var bytes = new byte[length];
        new Random(length).NextBytes(bytes);
        return bytes;
    }

    private async Task<TestBrowser> SignedInAsync(string email, long? quotaBytes = null)
    {
        await factory.CreateUserAsync(email, quotaBytes: quotaBytes);
        var browser = factory.CreateBrowser();
        await browser.SignInAsync(email);
        return browser;
    }

    [Fact]
    public async Task Chunked_upload_round_trips_byte_for_byte_and_supports_range_requests()
    {
        using var browser = await SignedInAsync("roundtrip@example.test");
        var content = RandomBytes((64 * 1024 * 3) + 777);

        var id = await browser.UploadAsync("holiday clip.mp4", content);

        Assert.Contains("holiday clip.mp4", await browser.GetPageAsync("/files"), StringComparison.Ordinal);

        using var download = await browser.Http.GetAsync($"/files/{id}/download");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(SHA256.HashData(content), SHA256.HashData(await download.Content.ReadAsByteArrayAsync()));

        using var range = new HttpRequestMessage(HttpMethod.Get, $"/files/{id}/content");
        range.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 99);
        using var partial = await browser.Http.SendAsync(range);
        Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
        Assert.Equal(100, (await partial.Content.ReadAsByteArrayAsync()).Length);
        Assert.Equal("video/mp4", partial.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Api_rejects_requests_without_the_csrf_header()
    {
        using var browser = await SignedInAsync("nocsrf@example.test");

        using var response = await browser.ApiAsync(HttpMethod.Post, "/api/uploads", JsonContent.Create(new { fileName = "a.pdf", sizeBytes = 5 }), withToken: false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("evil.exe", 10, 415)]
    [InlineData("script.html", 10, 415)]
    [InlineData("no-extension", 10, 415)]
    [InlineData("huge.mp4", 10L * 1024 * 1024 + 1, 413)]
    public async Task Start_rejects_disallowed_files(string fileName, long sizeBytes, int expected)
    {
        using var browser = await SignedInAsync($"reject-{expected}-{Guid.NewGuid():N}@example.test");

        using var response = await browser.ApiAsync(HttpMethod.Post, "/api/uploads", JsonContent.Create(new { fileName, sizeBytes }));

        Assert.Equal(expected, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Uploads_beyond_the_users_quota_are_refused_with_507()
    {
        using var browser = await SignedInAsync("tiny-quota@example.test", quotaBytes: 100 * 1024);

        await browser.UploadAsync("small.pdf", RandomBytes(60 * 1024));
        using var response = await browser.ApiAsync(HttpMethod.Post, "/api/uploads", JsonContent.Create(new { fileName = "more.pdf", sizeBytes = 60 * 1024 }));

        Assert.Equal(HttpStatusCode.InsufficientStorage, response.StatusCode);
    }

    [Fact]
    public async Task Unlimited_quota_allows_uploads_beyond_the_system_default()
    {
        using var factoryWithSmallDefault = new TrunkFactory(new() { ["Storage:UserQuotaBytes"] = "1024" });
        await factoryWithSmallDefault.CreateUserAsync(TrunkFactory.AdminEmail, admin: true);
        await factoryWithSmallDefault.CreateUserAsync("default@example.test");
        await factoryWithSmallDefault.CreateUserAsync("unlimited@example.test", quotaBytes: 0);

        using var limited = factoryWithSmallDefault.CreateBrowser();
        await limited.SignInAsync("default@example.test");
        using var refused = await limited.ApiAsync(HttpMethod.Post, "/api/uploads", JsonContent.Create(new { fileName = "a.pdf", sizeBytes = 2048 }));
        Assert.Equal(HttpStatusCode.InsufficientStorage, refused.StatusCode);

        using var unlimited = factoryWithSmallDefault.CreateBrowser();
        await unlimited.SignInAsync("unlimited@example.test");
        await unlimited.UploadAsync("a.pdf", RandomBytes(2048));
    }

    [Fact]
    public async Task Users_cannot_see_or_touch_each_others_files()
    {
        using var owner = await SignedInAsync("owner@example.test");
        var id = await owner.UploadAsync("private.pdf", RandomBytes(1000));

        using var other = await SignedInAsync("snoop@example.test");
        Assert.DoesNotContain("private.pdf", await other.GetPageAsync("/files"), StringComparison.Ordinal);

        using (var download = await other.Http.GetAsync($"/files/{id}/download"))
        {
            Assert.Equal(HttpStatusCode.NotFound, download.StatusCode);
        }

        using (var content = await other.Http.GetAsync($"/files/{id}/content"))
        {
            Assert.Equal(HttpStatusCode.NotFound, content.StatusCode);
        }

        using (var delete = await other.SubmitAsync("/files", $"/files/{id}/delete", new Dictionary<string, string>()))
        {
            Assert.NotEqual(HttpStatusCode.Redirect, delete.StatusCode);
        }

        using var stillThere = await owner.Http.GetAsync($"/files/{id}/download");
        Assert.Equal(HttpStatusCode.OK, stillThere.StatusCode);
    }

    [Fact]
    public async Task Upload_sessions_belong_to_their_creator()
    {
        using var owner = await SignedInAsync("session-owner@example.test");
        using var start = await owner.ApiAsync(HttpMethod.Post, "/api/uploads", JsonContent.Create(new { fileName = "a.pdf", sizeBytes = 10 }));
        var uploadId = (await start.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("uploadId").GetGuid();

        using var other = await SignedInAsync("session-thief@example.test");
        using var chunk = await other.ApiAsync(HttpMethod.Put, $"/api/uploads/{uploadId}/chunks/0", new ByteArrayContent(new byte[10]));
        Assert.Equal(HttpStatusCode.NotFound, chunk.StatusCode);
        using var abort = await other.ApiAsync(HttpMethod.Delete, $"/api/uploads/{uploadId}");
        Assert.Equal(HttpStatusCode.NotFound, abort.StatusCode);
    }

    [Fact]
    public async Task Completing_before_all_chunks_arrive_is_a_conflict_and_abort_cleans_up()
    {
        using var browser = await SignedInAsync("partial@example.test");
        using var start = await browser.ApiAsync(HttpMethod.Post, "/api/uploads", JsonContent.Create(new { fileName = "a.pdf", sizeBytes = 100_000 }));
        var uploadId = (await start.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("uploadId").GetGuid();

        using var complete = await browser.ApiAsync(HttpMethod.Post, $"/api/uploads/{uploadId}/complete");
        Assert.Equal(HttpStatusCode.Conflict, complete.StatusCode);

        using var abort = await browser.ApiAsync(HttpMethod.Delete, $"/api/uploads/{uploadId}");
        Assert.Equal(HttpStatusCode.NoContent, abort.StatusCode);
        using var again = await browser.ApiAsync(HttpMethod.Delete, $"/api/uploads/{uploadId}");
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task Legacy_upload_links_resolve_only_for_the_owner()
    {
        using var owner = await SignedInAsync("legacy-owner@example.test");
        var id = await owner.UploadAsync("old video.mp4", RandomBytes(1000));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Trunk.Web.Data.AppDbContext>();
            var file = await db.Files.SingleAsync(f => f.Id == id);
            file.LegacyPath = Trunk.Web.Controllers.LegacyRedirectController.LegacyUploadPrefix + "636000000000000000_old.mp4";
            await db.SaveChangesAsync();
        }

        using (var hit = await owner.Http.GetAsync("/UploadMediaFiles/636000000000000000_old.mp4"))
        {
            Assert.Equal(HttpStatusCode.Redirect, hit.StatusCode);
            Assert.EndsWith($"/files/{id}/content", hit.Headers.Location?.OriginalString, StringComparison.OrdinalIgnoreCase);
        }

        using (var miss = await owner.Http.GetAsync("/UploadMediaFiles/unknown.mp4"))
        {
            Assert.Equal(HttpStatusCode.NotFound, miss.StatusCode);
        }

        using var other = await SignedInAsync("legacy-other@example.test");
        using var denied = await other.Http.GetAsync("/UploadMediaFiles/636000000000000000_old.mp4");
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
    }

    [Fact]
    public async Task Owner_can_delete_a_file()
    {
        using var browser = await SignedInAsync("deleter@example.test");
        var id = await browser.UploadAsync("old.pdf", RandomBytes(500));

        using (var delete = await browser.SubmitAsync("/files", $"/files/{id}/delete", new Dictionary<string, string>()))
        {
            Assert.Equal(HttpStatusCode.Redirect, delete.StatusCode);
        }

        Assert.Contains("File deleted", await browser.GetPageAsync("/files"), StringComparison.Ordinal);
        using var gone = await browser.Http.GetAsync($"/files/{id}/download");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }
}
