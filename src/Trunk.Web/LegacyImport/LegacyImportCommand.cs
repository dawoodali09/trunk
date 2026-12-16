using System.Globalization;
using System.Text;

namespace Trunk.Web.LegacyImport;

/// <summary>
/// <c>dotnet Trunk.Web.dll import-legacy --manifest &lt;csv&gt; --files &lt;dir&gt; --owner &lt;email|username&gt; [--dry-run] [--report &lt;csv&gt;] [--timezone &lt;id&gt;]</c>
/// </summary>
public static class LegacyImportCommand
{
    public const string Name = "import-legacy";

    public const int Success = 0;
    public const int Fatal = 1;
    public const int CompletedWithProblems = 2;

    public const string Usage =
        "Usage: import-legacy --manifest <MediaFiles.csv> --files <UploadMediaFiles dir> --owner <email|username> [--dry-run] [--report <report.csv>] [--timezone <IANA id>]";

    public static bool IsInvocation(string[] args) => args.Length > 0 && string.Equals(args[0], Name, StringComparison.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter output, CancellationToken ct = default)
    {
        if (!TryParse(args.Skip(1).ToArray(), out var options, out var reportPath, out var error))
        {
            await output.WriteLineAsync(error);
            await output.WriteLineAsync(Usage);
            return Fatal;
        }

        LegacyImportReport report;
        try
        {
            await using var scope = services.CreateAsyncScope();
            report = await scope.ServiceProvider.GetRequiredService<LegacyImporter>().ImportAsync(options, ct);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or IOException or UnauthorizedAccessException)
        {
            await output.WriteLineAsync("Import aborted: " + ex.Message);
            return Fatal;
        }

        await WriteSummaryAsync(report, output);
        if (reportPath is not null)
        {
            await File.WriteAllTextAsync(reportPath, ToCsv(report), new UTF8Encoding(false), ct);
            await output.WriteLineAsync($"Report written to {reportPath}");
        }

        return report.HasProblems ? CompletedWithProblems : Success;
    }

    public static bool TryParse(string[] args, out LegacyImportOptions options, out string? reportPath, out string error)
    {
        options = null!;
        reportPath = null;
        string? manifest = null, files = null, owner = null, zone = null;
        var dryRun = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "--dry-run")
            {
                dryRun = true;
                continue;
            }

            if (arg is not ("--manifest" or "--files" or "--owner" or "--report" or "--timezone"))
            {
                error = $"Unknown argument '{arg}'.";
                return false;
            }

            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                error = $"Missing value for {arg}.";
                return false;
            }

            var value = args[++i];
            switch (arg)
            {
                case "--manifest": manifest = value; break;
                case "--files": files = value; break;
                case "--owner": owner = value; break;
                case "--report": reportPath = value; break;
                case "--timezone": zone = value; break;
            }
        }

        if (manifest is null || files is null || owner is null)
        {
            error = "--manifest, --files and --owner are required.";
            return false;
        }

        options = new LegacyImportOptions(manifest, files, owner, dryRun, zone ?? LegacyImportOptions.DefaultTimeZone);
        error = string.Empty;
        return true;
    }

    private static async Task WriteSummaryAsync(LegacyImportReport report, TextWriter output)
    {
        static string Size(long bytes) => (bytes / (1024d * 1024d)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";

        await output.WriteLineAsync(report.DryRun ? "DRY RUN — nothing was written." : "Import finished.");
        await output.WriteLineAsync($"Owner:              {report.OwnerEmail}");
        await output.WriteLineAsync($"Manifest rows:      {report.Rows.Count}");
        if (report.DryRun)
        {
            await output.WriteLineAsync($"Would import:       {report.Count(LegacyRowOutcome.WouldImport)} ({Size(report.Bytes(LegacyRowOutcome.WouldImport))})");
        }
        else
        {
            await output.WriteLineAsync($"Imported:           {report.Count(LegacyRowOutcome.Imported)} ({Size(report.Bytes(LegacyRowOutcome.Imported))})");
        }

        await output.WriteLineAsync($"Already imported:   {report.Count(LegacyRowOutcome.AlreadyImported)}");
        await output.WriteLineAsync($"Missing on disk:    {report.Count(LegacyRowOutcome.Missing)}");
        await output.WriteLineAsync($"Invalid rows:       {report.Count(LegacyRowOutcome.Invalid)}");
        await output.WriteLineAsync($"Failed:             {report.Count(LegacyRowOutcome.Failed)}");
        await output.WriteLineAsync($"Warnings:           {report.Warnings}");
        await output.WriteLineAsync($"Unreferenced files: {report.UnreferencedFiles.Count} (on disk, not in the manifest; not imported)");

        foreach (var row in report.Rows.Where(r => r.Outcome is LegacyRowOutcome.Missing or LegacyRowOutcome.Invalid or LegacyRowOutcome.Failed).Take(20))
        {
            await output.WriteLineAsync($"  line {row.Line} mediaid {row.MediaId?.ToString(CultureInfo.InvariantCulture) ?? "?"}: {row.Outcome} — {row.Detail}");
        }
    }

    public static string ToCsv(LegacyImportReport report)
    {
        static string Q(string? value) => value is null ? string.Empty : "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

        var csv = new StringBuilder("line,mediaid,legacy_name,display_name,outcome,bytes,detail\r\n");
        foreach (var r in report.Rows)
        {
            csv.Append(CultureInfo.InvariantCulture, $"{r.Line},{r.MediaId},{Q(r.LegacyName)},{Q(r.DisplayName)},{r.Outcome},{r.Bytes},{Q(r.Detail)}\r\n");
        }

        foreach (var name in report.UnreferencedFiles)
        {
            csv.Append(CultureInfo.InvariantCulture, $",,{Q(name)},,Unreferenced,0,\r\n");
        }

        return csv.ToString();
    }
}
