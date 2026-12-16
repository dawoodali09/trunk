using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Trunk.Tests.Infrastructure;

/// <summary>A cookie-holding client that behaves like a browser: it reads antiforgery tokens from pages before posting.</summary>
public sealed partial class TestBrowser(HttpClient http) : IDisposable
{
    public HttpClient Http => http;

    /// <summary>The page-level token from the <c>csrf-token</c> meta tag, refreshed by every page load.</summary>
    public string? ApiToken { get; private set; }

    public async Task<string> GetPageAsync(string url)
    {
        using var response = await http.GetAsync(url);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {url} returned {(int)response.StatusCode}.");
        var html = await response.Content.ReadAsStringAsync();
        var meta = MetaToken().Match(html);
        if (meta.Success)
        {
            ApiToken = WebUtility.HtmlDecode(meta.Groups[1].Value);
        }

        return html;
    }

    /// <summary>Loads <paramref name="formPage"/> to obtain a form token, then posts the fields to <paramref name="action"/>.</summary>
    public async Task<HttpResponseMessage> SubmitAsync(string formPage, string action, IDictionary<string, string> fields)
    {
        var html = await GetPageAsync(formPage);
        var token = FormToken().Match(html);
        Assert.True(token.Success, $"No antiforgery token on {formPage}.");
        var body = new Dictionary<string, string>(fields) { ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token.Groups[1].Value) };
        return await http.PostAsync(action, new FormUrlEncodedContent(body));
    }

    public Task<HttpResponseMessage> SubmitAsync(string url, IDictionary<string, string> fields) => SubmitAsync(url, url, fields);

    public async Task<HttpResponseMessage> LoginAsync(string login, string password = TrunkFactory.Password) =>
        await SubmitAsync("/account/login", new Dictionary<string, string> { ["Login"] = login, ["Password"] = password });

    public async Task SignInAsync(string login)
    {
        using var response = await LoginAsync(login);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        await GetPageAsync("/files");
    }

    public Task<HttpResponseMessage> ApiAsync(HttpMethod method, string url, HttpContent? content = null, bool withToken = true)
    {
        var request = new HttpRequestMessage(method, url) { Content = content };
        if (withToken && ApiToken is not null)
        {
            request.Headers.Add("X-CSRF-TOKEN", ApiToken);
        }

        return http.SendAsync(request);
    }

    /// <summary>Runs the full chunked upload protocol used by uploads.js and returns the new file id.</summary>
    public async Task<Guid> UploadAsync(string fileName, byte[] content)
    {
        using var start = await ApiAsync(HttpMethod.Post, "/api/uploads", JsonContent.Create(new { fileName, sizeBytes = content.LongLength }));
        Assert.True(start.StatusCode == HttpStatusCode.Created, $"Start upload returned {(int)start.StatusCode}: {await start.Content.ReadAsStringAsync()}");
        var session = await start.Content.ReadFromJsonAsync<JsonElement>();
        var uploadId = session.GetProperty("uploadId").GetGuid();
        var chunkSize = session.GetProperty("chunkSize").GetInt32();
        var totalChunks = session.GetProperty("totalChunks").GetInt32();

        for (var i = 0; i < totalChunks; i++)
        {
            var offset = i * chunkSize;
            var chunk = new ByteArrayContent(content, offset, Math.Min(chunkSize, content.Length - offset));
            using var put = await ApiAsync(HttpMethod.Put, $"/api/uploads/{uploadId}/chunks/{i}", chunk);
            Assert.True(put.IsSuccessStatusCode, $"Chunk {i} returned {(int)put.StatusCode}.");
        }

        using var complete = await ApiAsync(HttpMethod.Post, $"/api/uploads/{uploadId}/complete");
        Assert.True(complete.IsSuccessStatusCode, $"Complete returned {(int)complete.StatusCode}.");
        return (await complete.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    public void Dispose() => http.Dispose();

    [GeneratedRegex("name=\"csrf-token\" content=\"([^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex MetaToken();

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex FormToken();
}
