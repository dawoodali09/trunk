using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Trunk.Web.Controllers;
using Trunk.Web.Data;
using Trunk.Web.Domain;
using Trunk.Web.Services;

namespace Trunk.Web.LegacyImport;

/// <param name="ManifestPath">CSV export of the legacy <c>MediaFiles</c> table, or <c>null</c> to import every file in the folder
/// using only its stored name (no legacy database needed).</param>
public sealed record LegacyImportOptions(
    string? ManifestPath,
    string FilesPath,
    string Owner,
    bool DryRun,
    string TimeZoneId = LegacyImportOptions.DefaultTimeZone)
{
    /// <summary>The legacy server stamped file names with its local time (New Zealand).</summary>
    public const string DefaultTimeZone = "Pacific/Auckland";
}

public enum LegacyRowOutcome
{
    Imported,
    WouldImport,
    AlreadyImported,
    Missing,
    Invalid,
    Failed,
}

public sealed record LegacyRowResult(int Line, int? MediaId, string? LegacyName, string? DisplayName, LegacyRowOutcome Outcome, long Bytes, string? Detail);

public sealed class LegacyImportReport
{
    public required bool DryRun { get; init; }

    public required string OwnerEmail { get; init; }

    public List<LegacyRowResult> Rows { get; } = [];

    /// <summary>Files present in the legacy folder that no manifest row refers to (never listed by the old app).</summary>
    public List<string> UnreferencedFiles { get; } = [];

    public int Count(LegacyRowOutcome outcome) => Rows.Count(r => r.Outcome == outcome);

    public long Bytes(LegacyRowOutcome outcome) => Rows.Where(r => r.Outcome == outcome).Sum(r => r.Bytes);

    public int Warnings => Rows.Count(r => r.Detail is not null && r.Outcome is LegacyRowOutcome.Imported or LegacyRowOutcome.WouldImport);

    public bool HasProblems => Rows.Any(r => r.Outcome is LegacyRowOutcome.Missing or LegacyRowOutcome.Invalid or LegacyRowOutcome.Failed);
}

/// <summary>
/// Imports the legacy <c>UploadMediaFiles</c> folder (optionally with a CSV export of the <c>MediaFiles</c> table) into one owner's private library.
/// Idempotent: files already imported (by <c>mediaid</c>, or by their legacy path) are skipped, so the same command can be re-run at cutover.
/// The legacy folder is only ever read.
/// </summary>
public sealed partial class LegacyImporter(
    AppDbContext db,
    UserManager<ApplicationUser> users,
    IFileStore store,
    ILogger<LegacyImporter> logger)
{
    private const string LegacyFolder = "UploadMediaFiles/";

    public async Task<LegacyImportReport> ImportAsync(LegacyImportOptions options, CancellationToken ct = default)
    {
        var owner = await users.FindByEmailAsync(options.Owner) ?? await users.FindByNameAsync(options.Owner)
            ?? throw new InvalidOperationException($"Owner '{options.Owner}' was not found. Create the account in Trunk first.");

        var filesRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.FilesPath));
        if (!Directory.Exists(filesRoot))
        {
            throw new DirectoryNotFoundException($"Legacy files folder '{filesRoot}' does not exist.");
        }

        var zone = FindTimeZone(options.TimeZoneId);

        // Legacy paths came from Windows, so match names case-insensitively even when running on Linux.
        var onDisk = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(filesRoot).Order(StringComparer.OrdinalIgnoreCase))
        {
            onDisk.TryAdd(Path.GetFileName(path), path);
        }

        var folderOnly = options.ManifestPath is null;
        IReadOnlyList<LegacyRow> rows;
        if (folderOnly)
        {
            rows = onDisk.Keys.Select((name, i) => new LegacyRow(i + 1, null, null, null, "~/" + LegacyFolder + name)).ToList();
        }
        else
        {
            using var reader = new StreamReader(options.ManifestPath!, detectEncodingFromByteOrderMarks: true);
            rows = LegacyManifest.Read(reader);
        }

        var imported = (await db.Files.Where(f => f.LegacyId != null).Select(f => f.LegacyId!.Value).ToListAsync(ct)).ToHashSet();
        var importedPaths = (await db.Files.Where(f => f.LegacyPath != null).Select(f => f.LegacyPath!).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<int>();
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var report = new LegacyImportReport { DryRun = options.DryRun, OwnerEmail = owner.Email ?? options.Owner };

        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var name = LegacyFileName(row.FilePath);
            if (name is not null)
            {
                referenced.Add(name);
            }

            if (folderOnly)
            {
                // Without the legacy table the old link is the identity, so re-runs skip files already imported.
                if (importedPaths.Contains(LegacyRedirectController.LegacyUploadPrefix + name))
                {
                    report.Rows.Add(new(row.Line, null, name, null, LegacyRowOutcome.AlreadyImported, 0, null));
                    continue;
                }
            }
            else if (row.MediaId is not { } id)
            {
                report.Rows.Add(new(row.Line, null, name, null, LegacyRowOutcome.Invalid, 0, "Row has no numeric mediaid."));
                continue;
            }
            else if (!seen.Add(id))
            {
                report.Rows.Add(new(row.Line, id, name, null, LegacyRowOutcome.Invalid, 0, "Duplicate mediaid in manifest."));
                continue;
            }
            else if (imported.Contains(id) || (name is not null && importedPaths.Contains(LegacyRedirectController.LegacyUploadPrefix + name)))
            {
                report.Rows.Add(new(row.Line, id, name, null, LegacyRowOutcome.AlreadyImported, 0, null));
                continue;
            }

            var mediaId = row.MediaId;
            if (name is null)
            {
                report.Rows.Add(new(row.Line, mediaId, null, null, LegacyRowOutcome.Invalid, 0, $"Unrecognised filepath '{row.FilePath}'; expected ~/UploadMediaFiles/<name>."));
                continue;
            }

            if (Path.GetExtension(name).Length > 16 || (LegacyRedirectController.LegacyUploadPrefix + name).Length > 400)
            {
                report.Rows.Add(new(row.Line, mediaId, name, null, LegacyRowOutcome.Invalid, 0, "File name or extension is too long to store."));
                continue;
            }

            if (!onDisk.TryGetValue(name, out var sourcePath))
            {
                report.Rows.Add(new(row.Line, mediaId, name, null, LegacyRowOutcome.Missing, 0, "File not found in the legacy folder."));
                continue;
            }

            report.Rows.Add(await ImportRowAsync(row, mediaId, name, sourcePath, owner.Id, zone, options.DryRun, ct));
        }

        report.UnreferencedFiles.AddRange(onDisk.Keys.Where(n => !referenced.Contains(n)).Order(StringComparer.OrdinalIgnoreCase));
        logger.LogInformation(
            "Legacy import {Mode} for {Owner}: {Imported} imported, {Already} already imported, {Missing} missing, {Invalid} invalid, {Failed} failed.",
            options.DryRun ? "dry run" : "run",
            report.OwnerEmail,
            report.Count(options.DryRun ? LegacyRowOutcome.WouldImport : LegacyRowOutcome.Imported),
            report.Count(LegacyRowOutcome.AlreadyImported),
            report.Count(LegacyRowOutcome.Missing),
            report.Count(LegacyRowOutcome.Invalid),
            report.Count(LegacyRowOutcome.Failed));
        return report;
    }

    private async Task<LegacyRowResult> ImportRowAsync(
        LegacyRow row, int? mediaId, string legacyName, string sourcePath, string ownerId, TimeZoneInfo? zone, bool dryRun, CancellationToken ct)
    {
        var extension = Path.GetExtension(legacyName).ToLowerInvariant();
        var known = FileTypePolicy.TryGet(extension, out var type);
        var displayName = DisplayNameFor(row.FileName, legacyName, extension);
        var size = new FileInfo(sourcePath).Length;

        var notes = new List<string>();
        if (!known)
        {
            notes.Add($"Type '{extension}' is not on the allow-list; it will be download-only.");
        }

        if (row.FileSizeKb is { } kb && Math.Abs((size / 1024) - kb) > 1)
        {
            notes.Add($"Size on disk ({size / 1024} KB) differs from the legacy record ({kb} KB).");
        }

        var detail = notes.Count > 0 ? string.Join(" ", notes) : null;
        if (dryRun)
        {
            return new(row.Line, mediaId, legacyName, displayName, LegacyRowOutcome.WouldImport, size, detail);
        }

        string? key = null;
        try
        {
            key = await store.ImportCopyAsync(sourcePath, ct);
            var (copied, sha256) = await HashAsync(store.GetPhysicalPath(key), ct);
            if (copied != size)
            {
                throw new IOException($"Copied {copied} bytes but the source has {size}.");
            }

            db.Files.Add(new StoredFile
            {
                Id = Guid.NewGuid(),
                OwnerId = ownerId,
                DisplayName = displayName,
                Extension = extension,
                ContentType = type.ContentType,
                Kind = type.Kind,
                SizeBytes = size,
                StorageKey = key,
                Sha256 = sha256,
                UploadedUtc = UploadedUtc(legacyName, sourcePath, zone),
                LegacyId = mediaId,
                LegacyPath = LegacyRedirectController.LegacyUploadPrefix + legacyName,
            });
            await db.SaveChangesAsync(ct);
            return new(row.Line, mediaId, legacyName, displayName, LegacyRowOutcome.Imported, size, detail);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (key is not null)
            {
                await store.DeleteAsync(key, CancellationToken.None);
            }

            logger.LogWarning(ex, "Legacy file {Name} (mediaid {MediaId}) failed to import.", legacyName, mediaId);
            return new(row.Line, mediaId, legacyName, displayName, LegacyRowOutcome.Failed, 0, ex.Message);
        }
    }

    /// <summary>Extracts the stored file name from a legacy path such as <c>~/UploadMediaFiles/clip_20240101120000.mp4</c>.</summary>
    public static string? LegacyFileName(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        var path = filePath.Trim().Replace('\\', '/').TrimStart('~').TrimStart('/');
        if (!path.StartsWith(LegacyFolder, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var name = path[LegacyFolder.Length..];
        return name.Length == 0 || name is "." or ".." || name.Contains('/') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('\\')
            ? null
            : name;
    }

    /// <summary>The legacy table stored the original name without its extension; the extension lives in the stored file name.</summary>
    public static string DisplayNameFor(string? legacyFileName, string legacyStoredName, string extension)
    {
        var baseName = string.IsNullOrWhiteSpace(legacyFileName)
            ? StampSuffix().Replace(Path.GetFileNameWithoutExtension(legacyStoredName), string.Empty)
            : legacyFileName.Trim();
        var full = extension.Length > 0 && !baseName.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? baseName + extension : baseName;
        return FileTypePolicy.SanitizeDisplayName(full);
    }

    /// <summary>Upload time from the legacy <c>_yyyyMMddHHmmss</c> name stamp (server local time), else the file's modified time.</summary>
    public static DateTime UploadedUtc(string legacyStoredName, string sourcePath, TimeZoneInfo? zone)
    {
        var match = StampSuffix().Match(Path.GetFileNameWithoutExtension(legacyStoredName));
        if (zone is not null && match.Success
            && DateTime.TryParseExact(match.Groups[1].Value, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            try
            {
                return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone);
            }
            catch (ArgumentException)
            {
                // Falls in a daylight-saving gap; use the file time instead.
            }
        }

        return File.GetLastWriteTimeUtc(sourcePath);
    }

    private static TimeZoneInfo? FindTimeZone(string id)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return null;
        }
    }

    private static async Task<(long Length, string Sha256)> HashAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, ct);
        return (stream.Length, Convert.ToHexStringLower(hash));
    }

    [GeneratedRegex(@"_(\d{14})$", RegexOptions.CultureInvariant)]
    private static partial Regex StampSuffix();
}
