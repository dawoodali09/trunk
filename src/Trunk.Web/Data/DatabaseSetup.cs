using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Trunk.Web.Data;

public static class DatabaseSetup
{
    public static bool IsSqlite(string? provider) =>
        string.Equals(provider, "Sqlite", StringComparison.OrdinalIgnoreCase);

    public static void Configure(DbContextOptionsBuilder options, string? provider, string connectionString)
    {
        if (IsSqlite(provider))
        {
            options.UseSqlite(connectionString);
        }
        else
        {
            options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure());
        }
    }
}

/// <summary>Used only by <c>dotnet ef</c>; migrations target SQL Server.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=Trunk_Design;Trusted_Connection=True");
        return new AppDbContext(builder.Options);
    }
}
