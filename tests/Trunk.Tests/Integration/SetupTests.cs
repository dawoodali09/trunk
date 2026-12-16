using System.Net;
using Trunk.Tests.Infrastructure;

namespace Trunk.Tests.Integration;

public sealed class SetupTests
{
    [Fact]
    public async Task First_run_setup_requires_the_server_token_and_then_disappears()
    {
        using var factory = new TrunkFactory();
        using var browser = factory.CreateBrowser();

        using (var login = await browser.Http.GetAsync("/account/login"))
        {
            Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
            Assert.EndsWith("/setup", login.Headers.Location?.OriginalString, StringComparison.OrdinalIgnoreCase);
        }

        Assert.True(File.Exists(factory.TokenPath));
        var token = (await File.ReadAllTextAsync(factory.TokenPath)).Trim();

        var fields = new Dictionary<string, string>
        {
            ["Token"] = "not-the-token",
            ["Email"] = TrunkFactory.AdminEmail,
            ["DisplayName"] = "Admin",
            ["Password"] = TrunkFactory.Password,
            ["ConfirmPassword"] = TrunkFactory.Password,
        };

        using (var wrong = await browser.SubmitAsync("/setup", fields))
        {
            Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
            Assert.Contains("setup token is invalid", await wrong.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        }

        Assert.Null(await factory.FindUserAsync(TrunkFactory.AdminEmail));

        fields["Token"] = token;
        using (var ok = await browser.SubmitAsync("/setup", fields))
        {
            Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
            Assert.EndsWith("/files", ok.Headers.Location?.OriginalString, StringComparison.OrdinalIgnoreCase);
        }

        Assert.False(File.Exists(factory.TokenPath));
        Assert.Contains("Welcome to Trunk", await browser.GetPageAsync("/files"), StringComparison.Ordinal);
        await browser.GetPageAsync("/admin/users");

        using var again = await browser.Http.GetAsync("/setup");
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }
}
