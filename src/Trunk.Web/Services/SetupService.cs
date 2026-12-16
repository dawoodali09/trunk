using System.Security.Cryptography;
using System.Text;
using Trunk.Web.Domain;
using Trunk.Web.Options;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Trunk.Web.Services;

/// <summary>
/// First-run administrator bootstrap. While no users exist, a one-time token is written to a file on the server
/// (never logged or shown in the browser). Whoever can read that file can create the first administrator.
/// </summary>
public sealed class SetupService(
    IServiceScopeFactory scopes,
    IOptions<SetupOptions> options,
    IHostEnvironment env,
    TimeProvider clock,
    ILogger<SetupService> logger)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly string _tokenPath = PathResolver.Resolve(env.ContentRootPath, options.Value.TokenPath);
    private volatile bool _completed;

    public string TokenPath => _tokenPath;

    public async Task<bool> IsSetupRequiredAsync(CancellationToken ct = default)
    {
        if (_completed)
        {
            return false;
        }

        using var scope = scopes.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var required = !await users.Users.AnyAsync(ct);
        if (!required)
        {
            _completed = true;
        }

        return required;
    }

    /// <summary>Creates the setup token file if setup is pending; removes a stale one otherwise.</summary>
    public async Task EnsureTokenAsync(CancellationToken ct = default)
    {
        if (!await IsSetupRequiredAsync(ct))
        {
            if (File.Exists(_tokenPath))
            {
                File.Delete(_tokenPath);
            }

            return;
        }

        if (!File.Exists(_tokenPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_tokenPath)!);
            var token = Base64UrlEncode(RandomNumberGenerator.GetBytes(24));
            await File.WriteAllTextAsync(_tokenPath, token, ct);
            TryRestrictPermissions(_tokenPath);
        }

        logger.LogWarning("No administrator exists yet. Open /setup and enter the one-time token stored in {TokenPath}.", _tokenPath);
    }

    public async Task<IdentityResult> CreateInitialAdminAsync(string? token, string email, string displayName, string password, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            if (!await IsSetupRequiredAsync(ct))
            {
                return IdentityResult.Failed(new IdentityError { Code = "SetupComplete", Description = "Setup has already been completed." });
            }

            if (!await ValidateTokenAsync(token, ct))
            {
                return IdentityResult.Failed(new IdentityError { Code = "InvalidSetupToken", Description = "The setup token is invalid." });
            }

            using var scope = scopes.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                DisplayName = displayName,
                CreatedUtc = clock.GetUtcNow().UtcDateTime,
            };

            var result = await users.CreateAsync(user, password);
            if (!result.Succeeded)
            {
                return result;
            }

            result = await users.AddToRolesAsync(user, [Roles.Admin, Roles.User]);
            if (!result.Succeeded)
            {
                await users.DeleteAsync(user);
                return result;
            }

            _completed = true;
            File.Delete(_tokenPath);
            logger.LogInformation("Initial administrator account created.");
            return IdentityResult.Success;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<bool> ValidateTokenAsync(string? provided, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(provided) || !File.Exists(_tokenPath))
        {
            return false;
        }

        var expected = (await File.ReadAllTextAsync(_tokenPath, ct)).Trim();
        return expected.Length > 0 && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(provided.Trim()),
            Encoding.UTF8.GetBytes(expected));
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static void TryRestrictPermissions(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
