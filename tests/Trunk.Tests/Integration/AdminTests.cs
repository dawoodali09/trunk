using System.Net;
using Trunk.Tests.Infrastructure;

namespace Trunk.Tests.Integration;

public sealed class AdminTests(SeededTrunkFactory factory) : IClassFixture<SeededTrunkFactory>
{
    private const long GiB = 1024L * 1024 * 1024;

    private async Task<TestBrowser> AdminAsync()
    {
        var browser = factory.CreateBrowser();
        await browser.SignInAsync(TrunkFactory.AdminEmail);
        return browser;
    }

    [Fact]
    public async Task Non_admins_cannot_reach_user_management()
    {
        await factory.CreateUserAsync("plain@example.test");
        using var browser = factory.CreateBrowser();
        await browser.SignInAsync("plain@example.test");

        foreach (var url in new[] { "/admin/users", "/admin/users/new" })
        {
            using var response = await browser.Http.GetAsync(url);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Contains("/account/access-denied", response.Headers.Location?.OriginalString, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain("/admin/users", await browser.GetPageAsync("/files"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Default", "", null)]
    [InlineData("Unlimited", "", 0L)]
    [InlineData("Custom", "0.5", GiB / 2)]
    [InlineData("Custom", "250", 250 * GiB)]
    public async Task Admin_assigns_a_storage_quota_when_creating_a_user(string mode, string gb, long? expectedBytes)
    {
        using var admin = await AdminAsync();
        var email = $"quota-{mode.ToLowerInvariant()}-{gb.Replace('.', '_')}@example.test";

        using var create = await admin.SubmitAsync("/admin/users/new", new Dictionary<string, string>
        {
            ["Email"] = email,
            ["DisplayName"] = "Quota Test",
            ["Password"] = TrunkFactory.Password,
            ["QuotaMode"] = mode,
            ["QuotaGb"] = gb,
            ["IsAdmin"] = "false",
        });

        Assert.Equal(HttpStatusCode.Redirect, create.StatusCode);
        var user = await factory.FindUserAsync(email);
        Assert.NotNull(user);
        Assert.Equal(expectedBytes, user.StorageQuotaBytes);
        Assert.Contains($"User {email} was created.", await admin.GetPageAsync("/admin/users"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Custom", "", "Enter the quota in GB.")]
    [InlineData("Custom", "0", "Enter a quota between 0.01 GB")]
    [InlineData("Custom", "-5", "Enter a quota between 0.01 GB")]
    public async Task Invalid_custom_quota_is_rejected(string mode, string gb, string message)
    {
        using var admin = await AdminAsync();
        var email = $"badquota-{Guid.NewGuid():N}@example.test";

        using var create = await admin.SubmitAsync("/admin/users/new", new Dictionary<string, string>
        {
            ["Email"] = email,
            ["DisplayName"] = "Bad Quota",
            ["Password"] = TrunkFactory.Password,
            ["QuotaMode"] = mode,
            ["QuotaGb"] = gb,
        });

        Assert.Equal(HttpStatusCode.OK, create.StatusCode);
        Assert.Contains(message, await create.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Null(await factory.FindUserAsync(email));
    }

    [Fact]
    public async Task Weak_passwords_are_rejected()
    {
        using var admin = await AdminAsync();
        using var create = await admin.SubmitAsync("/admin/users/new", new Dictionary<string, string>
        {
            ["Email"] = "weak@example.test",
            ["DisplayName"] = "Weak",
            ["Password"] = "short",
            ["QuotaMode"] = "Default",
        });

        Assert.Equal(HttpStatusCode.OK, create.StatusCode);
        Assert.Null(await factory.FindUserAsync("weak@example.test"));
    }

    [Fact]
    public async Task Admin_can_change_an_existing_users_quota()
    {
        var user = await factory.CreateUserAsync("change-quota@example.test");
        using var admin = await AdminAsync();

        using var save = await admin.SubmitAsync($"/admin/users/{user.Id}", new Dictionary<string, string>
        {
            ["Email"] = "change-quota@example.test",
            ["DisplayName"] = "Change Quota",
            ["QuotaMode"] = "Custom",
            ["QuotaGb"] = "2",
            ["IsAdmin"] = "false",
            ["IsDisabled"] = "false",
        });

        Assert.Equal(HttpStatusCode.Redirect, save.StatusCode);
        Assert.Equal(2 * GiB, (await factory.FindUserAsync("change-quota@example.test"))!.StorageQuotaBytes);
    }

    [Fact]
    public async Task Deleting_a_user_requires_typing_their_email_and_removes_their_files()
    {
        var user = await factory.CreateUserAsync("delete-me@example.test");
        using (var owner = factory.CreateBrowser())
        {
            await owner.SignInAsync("delete-me@example.test");
            await owner.UploadAsync("doomed.pdf", new byte[4096]);
        }

        var userFolderFiles = Directory.Exists(factory.FilesPath) ? Directory.GetFiles(factory.FilesPath, "*", SearchOption.AllDirectories).Length : 0;
        using var admin = await AdminAsync();

        using (var wrong = await admin.SubmitAsync($"/admin/users/{user.Id}", $"/admin/users/{user.Id}/delete", new Dictionary<string, string> { ["confirmEmail"] = "someone-else@example.test" }))
        {
            Assert.Equal(HttpStatusCode.Redirect, wrong.StatusCode);
        }

        Assert.NotNull(await factory.FindUserAsync("delete-me@example.test"));
        Assert.Contains("exactly to confirm", await admin.GetPageAsync($"/admin/users/{user.Id}"), StringComparison.Ordinal);

        using (var delete = await admin.SubmitAsync($"/admin/users/{user.Id}", $"/admin/users/{user.Id}/delete", new Dictionary<string, string> { ["confirmEmail"] = "delete-me@example.test" }))
        {
            Assert.Equal(HttpStatusCode.Redirect, delete.StatusCode);
        }

        Assert.Null(await factory.FindUserAsync("delete-me@example.test"));
        Assert.Contains("were deleted", await admin.GetPageAsync("/admin/users"), StringComparison.Ordinal);
        Assert.Equal(userFolderFiles - 1, Directory.GetFiles(factory.FilesPath, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task Admins_cannot_delete_themselves()
    {
        var self = await factory.FindUserAsync(TrunkFactory.AdminEmail);
        using var admin = await AdminAsync();

        Assert.DoesNotContain("Delete user and files", await admin.GetPageAsync($"/admin/users/{self!.Id}"), StringComparison.Ordinal);

        using var delete = await admin.SubmitAsync($"/admin/users/{self.Id}", $"/admin/users/{self.Id}/delete", new Dictionary<string, string> { ["confirmEmail"] = TrunkFactory.AdminEmail });
        Assert.NotNull(await factory.FindUserAsync(TrunkFactory.AdminEmail));
    }

    [Fact]
    public async Task Admin_can_reset_a_password_and_unlock_a_locked_out_user()
    {
        var user = await factory.CreateUserAsync("locked@example.test");
        using var victim = factory.CreateBrowser();
        for (var i = 0; i < 5; i++)
        {
            (await victim.LoginAsync("locked@example.test", "wrong password!!")).Dispose();
        }

        using var admin = await AdminAsync();
        Assert.Contains($"/admin/users/{user.Id}/unlock", await admin.GetPageAsync($"/admin/users/{user.Id}"), StringComparison.Ordinal);

        const string newPassword = "reset by the admin today";
        using (var reset = await admin.SubmitAsync($"/admin/users/{user.Id}", $"/admin/users/{user.Id}/password", new Dictionary<string, string>
        {
            ["NewPassword"] = newPassword,
            ["ConfirmPassword"] = newPassword,
        }))
        {
            Assert.Equal(HttpStatusCode.Redirect, reset.StatusCode);
        }

        Assert.Contains("Password reset.", await admin.GetPageAsync($"/admin/users/{user.Id}"), StringComparison.Ordinal);

        // A reset also clears the lockout so the user can sign in with the new password straight away.
        using (var afterReset = await victim.LoginAsync("locked@example.test", newPassword))
        {
            Assert.Equal(HttpStatusCode.Redirect, afterReset.StatusCode);
        }

        var other = await factory.CreateUserAsync("locked-again@example.test");
        using var second = factory.CreateBrowser();
        for (var i = 0; i < 5; i++)
        {
            (await second.LoginAsync("locked-again@example.test", "wrong password!!")).Dispose();
        }

        using (var unlock = await admin.SubmitAsync($"/admin/users/{other.Id}", $"/admin/users/{other.Id}/unlock", new Dictionary<string, string>()))
        {
            Assert.Equal(HttpStatusCode.Redirect, unlock.StatusCode);
        }

        Assert.Contains("Account unlocked.", await admin.GetPageAsync($"/admin/users/{other.Id}"), StringComparison.Ordinal);
        using var login = await second.LoginAsync("locked-again@example.test");
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
    }

    [Fact]
    public async Task Mismatched_reset_passwords_are_refused()
    {
        var user = await factory.CreateUserAsync("mismatch@example.test");
        using var admin = await AdminAsync();

        using var reset = await admin.SubmitAsync($"/admin/users/{user.Id}", $"/admin/users/{user.Id}/password", new Dictionary<string, string>
        {
            ["NewPassword"] = "first long passphrase",
            ["ConfirmPassword"] = "second long passphrase",
        });

        Assert.Equal(HttpStatusCode.Redirect, reset.StatusCode);
        Assert.DoesNotContain("Password reset.", await admin.GetPageAsync($"/admin/users/{user.Id}"), StringComparison.Ordinal);
        using var fresh = factory.CreateBrowser();
        using var login = await fresh.LoginAsync("mismatch@example.test");
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
    }

    [Fact]
    public async Task User_search_filters_the_list()
    {
        await factory.CreateUserAsync("findable-zebra@example.test");
        await factory.CreateUserAsync("hidden-yak@example.test");
        using var admin = await AdminAsync();

        var html = await admin.GetPageAsync("/admin/users?q=zebra");

        Assert.Contains("findable-zebra@example.test", html, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden-yak@example.test", html, StringComparison.Ordinal);
    }
}
