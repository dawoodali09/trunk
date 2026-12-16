using System.Net;
using Trunk.Tests.Infrastructure;

namespace Trunk.Tests.Integration;

public sealed class PublicSiteTests(SeededTrunkFactory factory) : IClassFixture<SeededTrunkFactory>
{
    [Theory]
    [InlineData("/")]
    [InlineData("/features")]
    [InlineData("/guide")]
    [InlineData("/about")]
    [InlineData("/contact")]
    [InlineData("/terms")]
    [InlineData("/privacy")]
    [InlineData("/account/login")]
    public async Task Public_pages_render_with_security_headers(string url)
    {
        using var browser = factory.CreateBrowser();
        using var response = await browser.Http.GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var csp = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        Assert.DoesNotContain("unsafe-inline", csp, StringComparison.Ordinal);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("SAMEORIGIN", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        Assert.True(response.Headers.Contains("Referrer-Policy"));
        Assert.True(response.Headers.Contains("Permissions-Policy"));
    }

    [Fact]
    public async Task Public_pages_make_no_unsubstantiated_environmental_claims()
    {
        using var browser = factory.CreateBrowser();
        foreach (var url in new[] { "/", "/features", "/guide", "/about", "/contact", "/terms", "/privacy" })
        {
            var html = await browser.GetPageAsync(url);
            foreach (var claim in new[] { "carbon neutral", "carbon-neutral", "100% green", "eco-friendly", "net zero", "climate positive" })
            {
                Assert.False(html.Contains(claim, StringComparison.OrdinalIgnoreCase), $"{url} contains \"{claim}\".");
            }
        }
    }

    [Fact]
    public async Task Health_endpoint_is_public()
    {
        using var browser = factory.CreateBrowser();
        using var response = await browser.Http.GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_page_shows_friendly_404()
    {
        using var browser = factory.CreateBrowser();
        using var response = await browser.Http.GetAsync("/no-such-page");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("Page not found", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/media-files", "/files")]
    [InlineData("/Home/MediaFiles", "/files")]
    [InlineData("/Home/Login", "/account/login")]
    [InlineData("/about-us", "/about")]
    [InlineData("/contact-us", "/contact")]
    public async Task Legacy_urls_redirect_permanently(string legacy, string target)
    {
        using var browser = factory.CreateBrowser();
        using var response = await browser.Http.GetAsync(legacy);

        Assert.Equal(HttpStatusCode.MovedPermanently, response.StatusCode);
        Assert.Equal(target, response.Headers.Location?.OriginalString, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Anonymous_users_are_sent_to_login_for_pages_and_get_401_from_the_api()
    {
        using var browser = factory.CreateBrowser();

        using var page = await browser.Http.GetAsync("/files");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.StartsWith("/account/login", page.Headers.Location?.PathAndQueryOrOriginal(), StringComparison.Ordinal);

        using var api = await browser.ApiAsync(HttpMethod.Post, "/api/uploads", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, api.StatusCode);
    }

    [Fact]
    public async Task Form_post_without_antiforgery_token_is_rejected_with_400_page()
    {
        using var browser = factory.CreateBrowser();
        await browser.GetPageAsync("/account/login");

        using var response = await browser.Http.PostAsync("/account/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Login"] = TrunkFactory.AdminEmail,
            ["Password"] = TrunkFactory.Password,
        }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Bad request", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}

internal static class UriExtensions
{
    public static string PathAndQueryOrOriginal(this Uri uri) => uri.IsAbsoluteUri ? uri.PathAndQuery : uri.OriginalString;
}
