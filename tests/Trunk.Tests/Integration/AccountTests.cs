using System.Net;
using Trunk.Tests.Infrastructure;

namespace Trunk.Tests.Integration;

public sealed class AccountTests(SeededTrunkFactory factory) : IClassFixture<SeededTrunkFactory>
{
    [Fact]
    public async Task Sign_in_and_sign_out()
    {
        await factory.CreateUserAsync("signin@example.test");
        using var browser = factory.CreateBrowser();

        using (var login = await browser.LoginAsync("signin@example.test"))
        {
            Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
            Assert.EndsWith("/files", login.Headers.Location?.OriginalString, StringComparison.OrdinalIgnoreCase);
        }

        await browser.GetPageAsync("/files");
        using (var logout = await browser.SubmitAsync("/files", "/account/logout", new Dictionary<string, string>()))
        {
            Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        }

        using var after = await browser.Http.GetAsync("/files");
        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
    }

    [Fact]
    public async Task Login_does_not_follow_external_return_urls()
    {
        await factory.CreateUserAsync("returnurl@example.test");
        using var browser = factory.CreateBrowser();

        using var login = await browser.SubmitAsync("/account/login", "/account/login", new Dictionary<string, string>
        {
            ["Login"] = "returnurl@example.test",
            ["Password"] = TrunkFactory.Password,
            ["ReturnUrl"] = "https://evil.example/phish",
        });

        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.DoesNotContain("evil.example", login.Headers.Location?.OriginalString, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Wrong_password_gives_generic_error_and_locks_out_after_five_attempts()
    {
        await factory.CreateUserAsync("lockout@example.test");
        using var browser = factory.CreateBrowser();

        for (var i = 0; i < 5; i++)
        {
            using var attempt = await browser.LoginAsync("lockout@example.test", "wrong password!!");
            Assert.Equal(HttpStatusCode.OK, attempt.StatusCode);
            if (i == 0)
            {
                Assert.Contains("password combination is not valid", await attempt.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }
        }

        using var locked = await browser.LoginAsync("lockout@example.test");
        Assert.Equal(HttpStatusCode.OK, locked.StatusCode);
        Assert.Contains("Too many failed attempts", await locked.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unknown_user_gets_the_same_message_as_wrong_password()
    {
        using var browser = factory.CreateBrowser();
        using var unknown = await browser.LoginAsync("nobody@example.test");
        Assert.Equal(HttpStatusCode.OK, unknown.StatusCode);
        Assert.Contains("password combination is not valid", await unknown.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Disabling_a_user_ends_their_session_and_blocks_sign_in()
    {
        var user = await factory.CreateUserAsync("disable-me@example.test");
        using var victim = factory.CreateBrowser();
        await victim.SignInAsync("disable-me@example.test");

        using var admin = factory.CreateBrowser();
        await admin.SignInAsync(TrunkFactory.AdminEmail);
        using (var save = await admin.SubmitAsync($"/admin/users/{user.Id}", new Dictionary<string, string>
        {
            ["Email"] = "disable-me@example.test",
            ["DisplayName"] = "Disabled",
            ["QuotaMode"] = "Default",
            ["IsAdmin"] = "false",
            ["IsDisabled"] = "true",
        }))
        {
            Assert.Equal(HttpStatusCode.Redirect, save.StatusCode);
        }

        using (var files = await victim.Http.GetAsync("/files"))
        {
            Assert.Equal(HttpStatusCode.Redirect, files.StatusCode);
            Assert.Contains("/account/login", files.Headers.Location?.OriginalString, StringComparison.OrdinalIgnoreCase);
        }

        using var relogin = await victim.LoginAsync("disable-me@example.test");
        Assert.Equal(HttpStatusCode.OK, relogin.StatusCode);
        Assert.Contains("This account is disabled", await relogin.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Change_password()
    {
        await factory.CreateUserAsync("changepw@example.test");
        using var browser = factory.CreateBrowser();
        await browser.SignInAsync("changepw@example.test");

        const string newPassword = "a brand new passphrase";
        using (var change = await browser.SubmitAsync("/account/password", new Dictionary<string, string>
        {
            ["CurrentPassword"] = TrunkFactory.Password,
            ["NewPassword"] = newPassword,
            ["ConfirmPassword"] = newPassword,
        }))
        {
            Assert.Equal(HttpStatusCode.Redirect, change.StatusCode);
        }

        using var fresh = factory.CreateBrowser();
        using var login = await fresh.LoginAsync("changepw@example.test", newPassword);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
    }
}

public sealed class RateLimitTests
{
    [Fact]
    public async Task Login_posts_are_rate_limited()
    {
        using var factory = new TrunkFactory(new() { ["Security:AuthRequestsPerMinute"] = "3" });
        await factory.CreateUserAsync(TrunkFactory.AdminEmail, admin: true);
        using var browser = factory.CreateBrowser();

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
        {
            using var response = await browser.LoginAsync("nobody@example.test", "wrong password!!");
            statuses.Add(response.StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, statuses[0]);
        Assert.Contains((HttpStatusCode)429, statuses);
    }
}
