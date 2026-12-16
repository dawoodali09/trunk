using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Trunk.Web.Domain;

namespace Trunk.Tests.Infrastructure;

/// <summary>
/// Hosts the real app in memory against a throw-away database and storage folder.
/// Runs in a non-Development environment so production error handling and security behaviour apply.
/// Uses SQLite by default; set <c>TRUNK_TEST_POSTGRES</c> to a server connection string (no database name)
/// to run against PostgreSQL with real migrations, one database per factory.
/// </summary>
public class TrunkFactory : WebApplicationFactory<Program>
{
    public const string AdminEmail = "admin@example.test";
    public const string Password = "correct horse battery";

    private static readonly string? PostgresServer = Environment.GetEnvironmentVariable("TRUNK_TEST_POSTGRES");

    private readonly Dictionary<string, string?> _overrides;
    private readonly string _postgresDatabase = $"trunk_test_{Guid.NewGuid():N}";

    public TrunkFactory() : this(new Dictionary<string, string?>())
    {
    }

    public TrunkFactory(Dictionary<string, string?> overrides)
    {
        _overrides = overrides;
    }

    public static bool UsesPostgres => !string.IsNullOrWhiteSpace(PostgresServer);

    public string Root { get; } = Path.Combine(Path.GetTempPath(), "trunk-tests", Guid.NewGuid().ToString("N"));

    public string TokenPath => Path.Combine(Root, "setup-token.txt");

    public string FilesPath => Path.Combine(Root, "files");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(Root);
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = UsesPostgres
                    ? PostgresConnection(_postgresDatabase)
                    : $"Data Source={Path.Combine(Root, "trunk.db")}",
                ["Database:Provider"] = UsesPostgres ? "Postgres" : "Sqlite",
                ["Storage:RootPath"] = FilesPath,
                ["Storage:TempPath"] = Path.Combine(Root, "tmp"),
                ["Storage:ChunkSizeBytes"] = "65536",
                ["Storage:MaxFileSizeBytes"] = "10485760",
                ["Setup:TokenPath"] = TokenPath,
                ["DataProtection:KeysPath"] = Path.Combine(Root, "keys"),
                ["Security:RequireSecureCookies"] = "false",
                ["Security:AuthRequestsPerMinute"] = "1000",
                ["Logging:LogLevel:Default"] = "Warning",
            };
            foreach (var (key, value) in _overrides)
            {
                settings[key] = value;
            }

            config.AddInMemoryCollection(settings);
        });
        builder.ConfigureServices(services =>
            services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero));
    }

    public TestBrowser CreateBrowser() =>
        new(CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true }));

    /// <summary>Creates a user directly through Identity, bypassing the admin UI.</summary>
    public async Task<ApplicationUser> CreateUserAsync(string email, bool admin = false, long? quotaBytes = null)
    {
        using var scope = Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            DisplayName = email.Split('@')[0],
            CreatedUtc = DateTime.UtcNow,
            StorageQuotaBytes = quotaBytes,
        };
        AssertSucceeded(await users.CreateAsync(user, Password));
        AssertSucceeded(await users.AddToRolesAsync(user, admin ? [Roles.Admin, Roles.User] : [Roles.User]));
        return user;
    }

    public async Task<ApplicationUser?> FindUserAsync(string email)
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        SqliteConnection.ClearAllPools();
        if (UsesPostgres)
        {
            DropPostgresDatabase();
        }

        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string PostgresConnection(string database) =>
        new NpgsqlConnectionStringBuilder(PostgresServer) { Database = database }.ConnectionString;

    private void DropPostgresDatabase()
    {
        NpgsqlConnection.ClearAllPools();
        using var connection = new NpgsqlConnection(PostgresConnection("postgres"));
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"DROP DATABASE IF EXISTS \"{_postgresDatabase}\" WITH (FORCE)";
        command.ExecuteNonQuery();
    }

    private static void AssertSucceeded(IdentityResult result) =>
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Description)));
}

/// <summary>Shared app with an administrator already set up, for tests that don't exercise first-run setup.</summary>
public sealed class SeededTrunkFactory : TrunkFactory, IAsyncLifetime
{
    public async Task InitializeAsync() => await CreateUserAsync(AdminEmail, admin: true);

    Task IAsyncLifetime.DisposeAsync() => Task.CompletedTask;
}
