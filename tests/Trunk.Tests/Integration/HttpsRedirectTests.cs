using System.Net;
using Trunk.Tests.Infrastructure;

namespace Trunk.Tests.Integration;

/// <summary>Production behind Cloudflare: the container listens on http only, with Security:HttpsPort = 443.</summary>
public sealed class HttpsRedirectTests : IDisposable
{
    private readonly TrunkFactory _factory = new(new Dictionary<string, string?> { ["Security:HttpsPort"] = "443" });

    [Theory]
    [InlineData("/", "https://localhost/")]
    [InlineData("/account/login?returnUrl=%2Ffiles", "https://localhost/account/login?returnUrl=%2Ffiles")]
    public async Task Plain_http_pages_redirect_to_https(string url, string expected)
    {
        using var browser = _factory.CreateBrowser();
        using var response = await browser.Http.GetAsync(url);

        Assert.Equal(HttpStatusCode.TemporaryRedirect, response.StatusCode);
        Assert.Equal(expected, response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task Health_check_stays_on_plain_http()
    {
        using var browser = _factory.CreateBrowser();
        using var response = await browser.Http.GetAsync("/healthz");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Https_requests_are_served_normally()
    {
        using var client = _factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
        });
        using var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    public void Dispose() => _factory.Dispose();
}
