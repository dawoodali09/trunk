using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Trunk.Web.Data;

public static class DatabaseSetup
{
	public static bool IsSqlite(string? provider) =>
		string.Equals(provider, "Sqlite", StringComparison.OrdinalIgnoreCase);

	public static bool IsPostgres(string? provider) =>
		string.Equals(provider, "Postgres", StringComparison.OrdinalIgnoreCase)
		|| string.Equals(provider, "PostgreSQL", StringComparison.OrdinalIgnoreCase);

	public static void Configure(DbContextOptionsBuilder options, string? provider, string connectionString)
	{
		if (IsSqlite(provider))
		{
			options.UseSqlite(connectionString);
		}
		else if (IsPostgres(provider))
		{
			options.UseNpgsql(connectionString, pg => pg.EnableRetryOnFailure());
		}
		else
		{
			throw new InvalidOperationException(
				$"Database:Provider '{provider}' is not supported. Use 'Postgres' (production) or 'Sqlite' (development and tests).");
		}
	}
}

/// <summary>Used only by <c>dotnet ef</c>; migrations target PostgreSQL. No connection is opened.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
	public AppDbContext CreateDbContext(string[] args)
	{
		var builder = new DbContextOptionsBuilder<AppDbContext>();
		builder.UseNpgsql("Host=localhost;Database=trunk_design;Username=trunk");
		return new AppDbContext(builder.Options);
	}
}
