namespace Trunk.Web.Options;

public sealed class StorageOptions
{
    public const string Section = "Storage";

    /// <summary>Root for committed files. Relative paths resolve against the content root. Must not be under wwwroot.</summary>
    public string RootPath { get; set; } = "App_Data/files";

    /// <summary>Root for in-flight chunked uploads.</summary>
    public string TempPath { get; set; } = "App_Data/uploads-tmp";

    /// <summary>Optional per-file limit; 0 (the default) means no limit beyond the user's storage quota (D-024).</summary>
    public long MaxFileSizeBytes { get; set; }

    /// <summary>Chunk size handed to clients. 5 MB keeps each request well under Cloudflare's body limit.</summary>
    public int ChunkSizeBytes { get; set; } = 5 * 1024 * 1024;

    public int MaxConcurrentSessionsPerUser { get; set; } = 6;

    /// <summary>Per-user storage quota; 0 disables the quota.</summary>
    public long UserQuotaBytes { get; set; } = 50L * 1024 * 1024 * 1024;

    public TimeSpan AbandonedSessionTimeout { get; set; } = TimeSpan.FromHours(24);

    public TimeSpan CleanupInterval { get; set; } = TimeSpan.FromHours(1);
}

public sealed class BrandOptions
{
    public const string Section = "Brand";

    public string Name { get; set; } = "Trunk";

    public string Tagline { get; set; } = "Keeps everything.";

    public string PublicHost { get; set; } = "trunk.appitome.au";

    /// <summary>Legal entity or person that operates this instance; named in the privacy policy and terms.</summary>
    public string OperatorName { get; set; } = "Appitome";

    /// <summary>Where users send privacy requests and support questions.</summary>
    public string ContactEmail { get; set; } = "support@appitome.au";

    public string Location { get; set; } = "Auckland, New Zealand";

    public string SupportHours { get; set; } = "Mon – Fri, 9:00 am – 5:00 pm (NZ time)";

    /// <summary>Date shown as "last updated" on the privacy policy and terms (ISO yyyy-MM-dd).</summary>
    public string PoliciesUpdated { get; set; } = "2026-12-16";
}

public sealed class SetupOptions
{
    public const string Section = "Setup";

    /// <summary>File that holds the one-time first-run setup token. Relative paths resolve against the content root.</summary>
    public string TokenPath { get; set; } = "App_Data/setup-token.txt";
}

public sealed class DatabaseOptions
{
    public const string Section = "Database";

    /// <summary>"Postgres" (default, uses migrations) or "Sqlite" (local development and tests).</summary>
    public string Provider { get; set; } = "Postgres";
}
