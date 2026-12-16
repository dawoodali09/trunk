using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Trunk.Tests.Infrastructure;
using Trunk.Web.Data;
using Trunk.Web.Domain;

namespace Trunk.Tests.Integration;

public sealed partial class FileSearchTests(SeededTrunkFactory factory) : IClassFixture<SeededTrunkFactory>
{
    private const long MB = 1024 * 1024;

    private sealed record Seed(string Name, FileKind Kind, long Size, DateTime Uploaded);

    private static readonly Seed[] Library =
    [
        new("Holiday Beach.mp4", FileKind.Video, 250 * MB, new DateTime(2024, 1, 10, 9, 0, 0, DateTimeKind.Utc)),
        new("holiday-dinner.jpg", FileKind.Image, 3 * MB, new DateTime(2024, 1, 12, 23, 59, 0, DateTimeKind.Utc)),
        new("Tax Return 2023.pdf", FileKind.Document, 1 * MB, new DateTime(2024, 3, 1, 0, 0, 0, DateTimeKind.Utc)),
        new("discount 50% off.pdf", FileKind.Document, 20 * MB, new DateTime(2024, 3, 2, 12, 0, 0, DateTimeKind.Utc)),
        new("my_notes [draft].txt", FileKind.Document, 2 * 1024, new DateTime(2024, 5, 5, 5, 5, 0, DateTimeKind.Utc)),
        new("backup.zip", FileKind.Archive, 100 * MB, new DateTime(2024, 6, 30, 23, 0, 0, DateTimeKind.Utc)),
        new("tool.exe", FileKind.Other, 10 * MB, new DateTime(2024, 7, 1, 0, 0, 0, DateTimeKind.Utc)),
    ];

    private async Task<TestBrowser> LibraryAsync(string email, IEnumerable<Seed> seeds)
    {
        var user = await factory.CreateUserAsync(email);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var seed in seeds)
            {
                db.Files.Add(new StoredFile
                {
                    Id = Guid.NewGuid(),
                    OwnerId = user.Id,
                    DisplayName = seed.Name,
                    Extension = Path.GetExtension(seed.Name),
                    ContentType = "application/octet-stream",
                    Kind = seed.Kind,
                    SizeBytes = seed.Size,
                    StorageKey = $"2024/01/{Guid.NewGuid():N}",
                    Sha256 = new string('0', 64),
                    UploadedUtc = seed.Uploaded,
                });
            }

            await db.SaveChangesAsync();
        }

        var browser = factory.CreateBrowser();
        await browser.SignInAsync(email);
        return browser;
    }

    private static async Task<List<string>> NamesAsync(TestBrowser browser, string url)
    {
        var html = await browser.GetPageAsync(url);
        return FileNameAttr().Matches(html).Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).ToList();
    }

    [Theory]
    [InlineData("holiday", new[] { "holiday-dinner.jpg", "Holiday Beach.mp4" })]
    [InlineData("HOLIDAY beach", new[] { "Holiday Beach.mp4" })]
    [InlineData("beach holiday", new[] { "Holiday Beach.mp4" })]
    [InlineData("50%", new[] { "discount 50% off.pdf" })]
    [InlineData("%", new[] { "discount 50% off.pdf" })]
    [InlineData("_", new[] { "my_notes [draft].txt" })]
    [InlineData("[draft]", new[] { "my_notes [draft].txt" })]
    [InlineData(".pdf", new[] { "discount 50% off.pdf", "Tax Return 2023.pdf" })]
    [InlineData("nothing-like-this", new string[0])]
    public async Task Search_matches_every_word_case_insensitively_and_treats_wildcards_literally(string q, string[] expected)
    {
        using var browser = await LibraryAsync($"search-{Guid.NewGuid():N}@example.test", Library);

        var names = await NamesAsync(browser, "/files?q=" + Uri.EscapeDataString(q));

        Assert.Equal(expected, names);
    }

    [Theory]
    [InlineData("kind=document", new[] { "my_notes [draft].txt", "discount 50% off.pdf", "Tax Return 2023.pdf" })]
    [InlineData("kind=Video", new[] { "Holiday Beach.mp4" })]
    [InlineData("kind=other", new[] { "tool.exe" })]
    [InlineData("size=small", new[] { "my_notes [draft].txt", "Tax Return 2023.pdf", "holiday-dinner.jpg" })]
    [InlineData("size=medium", new[] { "tool.exe", "discount 50% off.pdf" })]
    [InlineData("size=large", new[] { "backup.zip", "Holiday Beach.mp4" })]
    [InlineData("from=2024-01-12&to=2024-03-01", new[] { "Tax Return 2023.pdf", "holiday-dinner.jpg" })]
    [InlineData("from=2024-03-01&to=2024-01-12", new[] { "Tax Return 2023.pdf", "holiday-dinner.jpg" })]
    [InlineData("to=2024-01-10", new[] { "Holiday Beach.mp4" })]
    [InlineData("from=2024-06-30", new[] { "tool.exe", "backup.zip" })]
    [InlineData("kind=document&size=small&q=tax", new[] { "Tax Return 2023.pdf" })]
    public async Task Filters_by_type_size_and_inclusive_upload_dates(string query, string[] expected)
    {
        using var browser = await LibraryAsync($"filter-{Guid.NewGuid():N}@example.test", Library);

        Assert.Equal(expected, await NamesAsync(browser, "/files?" + query));
    }

    [Theory]
    [InlineData("", new[] { "tool.exe", "backup.zip", "my_notes [draft].txt", "discount 50% off.pdf", "Tax Return 2023.pdf", "holiday-dinner.jpg", "Holiday Beach.mp4" })]
    [InlineData("sort=oldest", new[] { "Holiday Beach.mp4", "holiday-dinner.jpg", "Tax Return 2023.pdf", "discount 50% off.pdf", "my_notes [draft].txt", "backup.zip", "tool.exe" })]
    [InlineData("sort=largest", new[] { "Holiday Beach.mp4", "backup.zip", "discount 50% off.pdf", "tool.exe", "holiday-dinner.jpg", "Tax Return 2023.pdf", "my_notes [draft].txt" })]
    [InlineData("sort=smallest&kind=document", new[] { "my_notes [draft].txt", "Tax Return 2023.pdf", "discount 50% off.pdf" })]
    public async Task Sorts_results(string query, string[] expected)
    {
        using var browser = await LibraryAsync($"sort-{Guid.NewGuid():N}@example.test", Library);

        Assert.Equal(expected, await NamesAsync(browser, "/files?" + query));
    }

    [Fact]
    public async Task Name_sort_is_alphabetical()
    {
        using var browser = await LibraryAsync($"name-{Guid.NewGuid():N}@example.test", [
            new("b.pdf", FileKind.Document, 1, DateTime.UtcNow),
            new("c.pdf", FileKind.Document, 1, DateTime.UtcNow.AddDays(-2)),
            new("a.pdf", FileKind.Document, 1, DateTime.UtcNow.AddDays(-1)),
        ]);

        Assert.Equal(["a.pdf", "b.pdf", "c.pdf"], await NamesAsync(browser, "/files?sort=name"));
    }

    [Fact]
    public async Task Search_never_returns_another_users_files()
    {
        using var owner = await LibraryAsync($"iso-a-{Guid.NewGuid():N}@example.test", [new("shared-word secret.pdf", FileKind.Document, 1, DateTime.UtcNow)]);
        using var other = await LibraryAsync($"iso-b-{Guid.NewGuid():N}@example.test", [new("shared-word mine.pdf", FileKind.Document, 1, DateTime.UtcNow)]);

        Assert.Equal(["shared-word mine.pdf"], await NamesAsync(other, "/files?q=shared-word"));
        Assert.Equal(["shared-word secret.pdf"], await NamesAsync(owner, "/files?q=shared-word"));
    }

    [Fact]
    public async Task Shows_filtered_count_selected_options_and_no_match_state()
    {
        using var browser = await LibraryAsync($"ui-{Guid.NewGuid():N}@example.test", Library);

        var filtered = await browser.GetPageAsync("/files?kind=document&q=pdf&sort=largest");
        Assert.Contains("2 of 7 files", filtered, StringComparison.Ordinal);
        Assert.Contains("<option value=\"document\" selected=\"selected\">Documents (3)</option>", filtered, StringComparison.Ordinal);
        Assert.Contains("<option value=\"largest\" selected=\"selected\">", filtered, StringComparison.Ordinal);
        Assert.Contains("value=\"pdf\"", filtered, StringComparison.Ordinal);

        var none = await browser.GetPageAsync("/files?q=zzzz");
        Assert.Contains("No files match", none, StringComparison.Ordinal);
        Assert.Contains("0 of 7 files", none, StringComparison.Ordinal);

        var all = await browser.GetPageAsync("/files");
        Assert.Contains("7 files", all, StringComparison.Ordinal);
        Assert.DoesNotContain(" of 7 files", all, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Type_filter_only_lists_kinds_the_user_has()
    {
        using var browser = await LibraryAsync($"kinds-{Guid.NewGuid():N}@example.test", [new("a.mp4", FileKind.Video, 1, DateTime.UtcNow)]);

        var html = await browser.GetPageAsync("/files");

        Assert.Contains(">Videos (1)</option>", html, StringComparison.Ordinal);
        Assert.DoesNotContain(">Images (", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Empty_library_shows_no_filter_form()
    {
        await factory.CreateUserAsync("empty-search@example.test");
        using var browser = factory.CreateBrowser();
        await browser.SignInAsync("empty-search@example.test");

        var html = await browser.GetPageAsync("/files");

        Assert.Contains("No files uploaded yet", html, StringComparison.Ordinal);
        Assert.DoesNotContain("file-filters", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("kind=99")]
    [InlineData("kind=banana&size=huge&sort=random")]
    [InlineData("from=not-a-date&to=2024-13-45")]
    [InlineData("page=-5")]
    [InlineData("page=999")]
    public async Task Invalid_filter_values_are_ignored(string query)
    {
        using var browser = await LibraryAsync($"bad-{Guid.NewGuid():N}@example.test", Library);

        using var response = await browser.Http.GetAsync("/files?" + query);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Long_search_text_is_truncated_not_rejected()
    {
        using var browser = await LibraryAsync($"long-{Guid.NewGuid():N}@example.test", Library);

        using var response = await browser.Http.GetAsync("/files?q=" + new string('a', 5000));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Pager_keeps_the_filters()
    {
        var seeds = Enumerable.Range(1, 30)
            .Select(i => new Seed($"report {i:00}.pdf", FileKind.Document, i, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(i)))
            .Append(new Seed("unrelated.mp4", FileKind.Video, 1, DateTime.UtcNow))
            .ToList();
        using var browser = await LibraryAsync($"pager-{Guid.NewGuid():N}@example.test", seeds);

        var first = await browser.GetPageAsync("/files?q=report&sort=oldest");
        Assert.Contains("Page 1 of 2", first, StringComparison.Ordinal);
        Assert.Contains("href=\"/files?q=report&amp;sort=oldest&amp;page=2\"", first, StringComparison.Ordinal);

        var second = await NamesAsync(browser, "/files?q=report&sort=oldest&page=2");
        Assert.Equal(Enumerable.Range(25, 6).Select(i => $"report {i:00}.pdf"), second);
    }

    [Theory]
    [InlineData("/files?q=holiday&kind=image", "/files?q=holiday&kind=image")]
    [InlineData("/files", "/files")]
    [InlineData("https://evil.example/files?x", "/files")]
    [InlineData("//evil.example/files", "/files")]
    [InlineData("/admin/users", "/files")]
    [InlineData("/files/../admin/users", "/files")]
    public async Task Delete_returns_to_the_filtered_list_only(string returnUrl, string expected)
    {
        using var browser = await LibraryAsync($"del-{Guid.NewGuid():N}@example.test", [new("delete-me.pdf", FileKind.Document, 1, DateTime.UtcNow)]);
        var html = await browser.GetPageAsync("/files");
        var id = DeleteAction().Match(html).Groups[1].Value;

        using var response = await browser.SubmitAsync("/files", $"/files/{id}/delete", new Dictionary<string, string> { ["returnUrl"] = returnUrl });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(expected, response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Delete_form_carries_the_current_filters()
    {
        using var browser = await LibraryAsync($"delform-{Guid.NewGuid():N}@example.test", Library);

        var html = await browser.GetPageAsync("/files?q=holiday&kind=image");

        Assert.Contains("name=\"returnUrl\" value=\"/files?q=holiday&amp;kind=image\"", html, StringComparison.Ordinal);
    }

    [GeneratedRegex("class=\"file-name\" title=\"([^\"]*)\"")]
    private static partial Regex FileNameAttr();

    [GeneratedRegex("action=\"/files/([0-9a-f-]{36})/delete\"")]
    private static partial Regex DeleteAction();
}
