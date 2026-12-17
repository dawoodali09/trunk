using System.Security.Cryptography;
using Trunk.Web.Data;
using Trunk.Web.Domain;
using Trunk.Web.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Trunk.Web.Services;

public enum UploadError
{
    None,
    NotFound,
    InvalidSize,
    TooLarge,
    QuotaExceeded,
    TooManySessions,
    InvalidChunk,
    Incomplete,
    InProgress,
}

public enum UploadState
{
    Uploading,
    Finalising,
    Complete,
}

public sealed record UploadStatus(UploadState State, StoredFile? File);

public sealed record UploadOutcome<T>(T? Value, UploadError Error, string? Message)
{
    public bool Succeeded => Error == UploadError.None;

    public static UploadOutcome<T> Ok(T value) => new(value, UploadError.None, null);

    public static UploadOutcome<T> Fail(UploadError error, string message) => new(default, error, message);
}

public sealed record UploadSessionInfo(Guid UploadId, int ChunkSizeBytes, int TotalChunks);

public sealed class UploadService(
    AppDbContext db,
    IFileStore store,
    IOptions<StorageOptions> options,
    IHostEnvironment env,
    TimeProvider clock,
    UploadCompletionTracker completions,
    ILogger<UploadService> logger)
{
    private readonly StorageOptions _options = options.Value;
    private readonly string _tempRoot = PathResolver.Resolve(env.ContentRootPath, options.Value.TempPath);

    public async Task<UploadOutcome<UploadSessionInfo>> StartAsync(string ownerId, string? fileName, long sizeBytes, CancellationToken ct)
    {
        var displayName = FileTypePolicy.SanitizeDisplayName(fileName);
        var extension = FileTypePolicy.NormalizeExtension(displayName);

        if (sizeBytes <= 0)
        {
            return UploadOutcome<UploadSessionInfo>.Fail(UploadError.InvalidSize, "Empty files cannot be uploaded.");
        }

        if (_options.MaxFileSizeBytes > 0 && sizeBytes > _options.MaxFileSizeBytes)
        {
            return UploadOutcome<UploadSessionInfo>.Fail(UploadError.TooLarge, $"Files must be {FormatMegabytes(_options.MaxFileSizeBytes)} or smaller.");
        }

        var activeSessions = await db.UploadSessions.Where(s => s.OwnerId == ownerId).ToListAsync(ct);
        if (activeSessions.Count >= _options.MaxConcurrentSessionsPerUser)
        {
            return UploadOutcome<UploadSessionInfo>.Fail(UploadError.TooManySessions, "Too many uploads in progress. Wait for one to finish and try again.");
        }

        if (await QuotaBytesAsync(ownerId, ct) is var quota and > 0)
        {
            var used = await UsedBytesAsync(ownerId, ct);
            var pending = activeSessions.Sum(s => s.ExpectedSizeBytes);
            if (used + pending + sizeBytes > quota)
            {
                return UploadOutcome<UploadSessionInfo>.Fail(UploadError.QuotaExceeded, "This upload would exceed your storage quota.");
            }
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var chunkSize = _options.ChunkSizeBytes;
        var session = new UploadSession
        {
            Id = Guid.NewGuid(),
            OwnerId = ownerId,
            FileName = displayName,
            Extension = extension,
            ExpectedSizeBytes = sizeBytes,
            ChunkSizeBytes = chunkSize,
            TotalChunks = (int)((sizeBytes + chunkSize - 1) / chunkSize),
            CreatedUtc = now,
            LastActivityUtc = now,
        };

        db.UploadSessions.Add(session);
        await db.SaveChangesAsync(ct);
        Directory.CreateDirectory(SessionDirectory(session.Id));

        return UploadOutcome<UploadSessionInfo>.Ok(new UploadSessionInfo(session.Id, session.ChunkSizeBytes, session.TotalChunks));
    }

    public async Task<UploadOutcome<int>> WriteChunkAsync(string ownerId, Guid uploadId, int index, Stream body, CancellationToken ct)
    {
        var session = await FindSessionAsync(ownerId, uploadId, ct);
        if (session is null)
        {
            return UploadOutcome<int>.Fail(UploadError.NotFound, "Upload session not found or expired.");
        }

        if (index < 0 || index >= session.TotalChunks)
        {
            return UploadOutcome<int>.Fail(UploadError.InvalidChunk, "Chunk index is out of range.");
        }

        var expected = session.ExpectedChunkLength(index);
        var directory = SessionDirectory(session.Id);
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $"{index:D6}.{Guid.NewGuid():N}.tmp");

        long written = 0;
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await body.ReadAsync(buffer, ct)) > 0)
                {
                    written += read;
                    if (written > expected)
                    {
                        break;
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
            }

            if (written != expected)
            {
                File.Delete(temporary);
                return UploadOutcome<int>.Fail(UploadError.InvalidChunk, $"Chunk {index} has the wrong size.");
            }

            File.Move(temporary, ChunkPath(session.Id, index), overwrite: true);
        }
        catch
        {
            TryDeleteFile(temporary);
            throw;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        await db.UploadSessions
            .Where(s => s.Id == session.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.LastActivityUtc, now), ct);

        return UploadOutcome<int>.Ok(index);
    }

    /// <summary>
    /// Assembles the chunks into the stored file. Idempotent: the stored file reuses the upload id, so a retry after
    /// a lost response returns the same file, and a retry while assembly is still running reports <see cref="UploadError.InProgress"/>.
    /// </summary>
    public async Task<UploadOutcome<StoredFile>> CompleteAsync(string ownerId, Guid uploadId, CancellationToken ct)
    {
        if (!completions.TryBegin(uploadId))
        {
            return UploadOutcome<StoredFile>.Fail(UploadError.InProgress, "This upload is still being finalised.");
        }

        try
        {
            return await AssembleAsync(ownerId, uploadId, ct);
        }
        finally
        {
            completions.End(uploadId);
        }
    }

    public async Task<UploadStatus?> StatusAsync(string ownerId, Guid uploadId, CancellationToken ct)
    {
        var file = await db.Files.AsNoTracking().FirstOrDefaultAsync(f => f.Id == uploadId && f.OwnerId == ownerId, ct);
        if (file is not null)
        {
            return new UploadStatus(UploadState.Complete, file);
        }

        // Checked before the session lookup: once assembly claims (deletes) the session, only the tracker knows about it.
        var finalising = completions.IsInProgress(uploadId);
        var session = await FindSessionAsync(ownerId, uploadId, ct);
        if (session is not null)
        {
            return new UploadStatus(finalising ? UploadState.Finalising : UploadState.Uploading, null);
        }

        if (finalising)
        {
            // The session is already claimed; the file row may have been written since the first lookup.
            file = await db.Files.AsNoTracking().FirstOrDefaultAsync(f => f.Id == uploadId && f.OwnerId == ownerId, ct);
            return file is not null ? new UploadStatus(UploadState.Complete, file) : new UploadStatus(UploadState.Finalising, null);
        }

        return null;
    }

    private async Task<UploadOutcome<StoredFile>> AssembleAsync(string ownerId, Guid uploadId, CancellationToken ct)
    {
        var existing = await db.Files.AsNoTracking().FirstOrDefaultAsync(f => f.Id == uploadId && f.OwnerId == ownerId, ct);
        if (existing is not null)
        {
            return UploadOutcome<StoredFile>.Ok(existing);
        }

        var session = await FindSessionAsync(ownerId, uploadId, ct);
        if (session is null)
        {
            return UploadOutcome<StoredFile>.Fail(UploadError.NotFound, "Upload session not found or expired.");
        }

        var missing = Enumerable.Range(0, session.TotalChunks)
            .Where(i =>
            {
                var info = new FileInfo(ChunkPath(session.Id, i));
                return !info.Exists || info.Length != session.ExpectedChunkLength(i);
            })
            .Take(5)
            .ToList();

        if (missing.Count > 0)
        {
            return UploadOutcome<StoredFile>.Fail(UploadError.Incomplete, $"Upload is incomplete; missing chunk(s): {string.Join(", ", missing)}.");
        }

        if (await QuotaBytesAsync(ownerId, ct) is var quota and > 0 && await UsedBytesAsync(ownerId, ct) + session.ExpectedSizeBytes > quota)
        {
            return UploadOutcome<StoredFile>.Fail(UploadError.QuotaExceeded, "This upload would exceed your storage quota.");
        }

        var directory = SessionDirectory(session.Id);
        var assembled = Path.Combine(directory, $"assembled-{Guid.NewGuid():N}.tmp");
        string sha256;
        long total = 0;

        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            await using (var output = new FileStream(assembled, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                for (var i = 0; i < session.TotalChunks; i++)
                {
                    await using var part = new FileStream(ChunkPath(session.Id, i), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                    int read;
                    while ((read = await part.ReadAsync(buffer, ct)) > 0)
                    {
                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), ct);
                        total += read;
                    }
                }
            }

            sha256 = Convert.ToHexStringLower(hash.GetHashAndReset());
        }

        if (total != session.ExpectedSizeBytes)
        {
            TryDeleteFile(assembled);
            return UploadOutcome<StoredFile>.Fail(UploadError.Incomplete, "Assembled file size does not match the declared size.");
        }

        // Claim the session atomically so concurrent completions cannot create duplicate files.
        var claimed = await db.UploadSessions
            .Where(s => s.Id == session.Id && s.OwnerId == ownerId)
            .ExecuteDeleteAsync(ct);
        if (claimed == 0)
        {
            TryDeleteFile(assembled);
            return UploadOutcome<StoredFile>.Fail(UploadError.NotFound, "Upload session not found or expired.");
        }

        FileTypePolicy.TryGet(session.Extension, out var type);
        var key = await store.CommitAsync(assembled, ct);
        var file = new StoredFile
        {
            Id = session.Id,
            OwnerId = ownerId,
            DisplayName = session.FileName,
            Extension = session.Extension,
            ContentType = type.ContentType,
            Kind = type.Kind,
            SizeBytes = total,
            StorageKey = key,
            Sha256 = sha256,
            UploadedUtc = clock.GetUtcNow().UtcDateTime,
        };

        try
        {
            db.Files.Add(file);
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            await store.DeleteAsync(key, CancellationToken.None);
            throw;
        }

        TryDeleteDirectory(directory);
        return UploadOutcome<StoredFile>.Ok(file);
    }

    public async Task<bool> AbortAsync(string ownerId, Guid uploadId, CancellationToken ct)
    {
        if (completions.IsInProgress(uploadId))
        {
            return false;
        }

        var deleted = await db.UploadSessions
            .Where(s => s.Id == uploadId && s.OwnerId == ownerId)
            .ExecuteDeleteAsync(ct);
        if (deleted > 0)
        {
            TryDeleteDirectory(SessionDirectory(uploadId));
        }

        return deleted > 0;
    }

    /// <summary>Removes sessions with no activity within the timeout, plus orphaned temp directories.</summary>
    public async Task<int> CleanupAbandonedAsync(CancellationToken ct)
    {
        var cutoff = clock.GetUtcNow().UtcDateTime - _options.AbandonedSessionTimeout;
        var expired = (await db.UploadSessions
            .Where(s => s.LastActivityUtc < cutoff)
            .Select(s => s.Id)
            .ToListAsync(ct))
            .Where(id => !completions.IsInProgress(id))
            .ToList();

        if (expired.Count > 0)
        {
            await db.UploadSessions.Where(s => expired.Contains(s.Id)).ExecuteDeleteAsync(ct);
            foreach (var id in expired)
            {
                TryDeleteDirectory(SessionDirectory(id));
            }
        }

        var removed = expired.Count;
        if (Directory.Exists(_tempRoot))
        {
            var live = (await db.UploadSessions.Select(s => s.Id).ToListAsync(ct)).ToHashSet();
            foreach (var dir in Directory.EnumerateDirectories(_tempRoot))
            {
                if (Guid.TryParseExact(Path.GetFileName(dir), "N", out var id) && (live.Contains(id) || completions.IsInProgress(id)))
                {
                    continue;
                }

                if (Directory.GetLastWriteTimeUtc(dir) < cutoff)
                {
                    TryDeleteDirectory(dir);
                    removed++;
                }
            }
        }

        if (removed > 0)
        {
            logger.LogInformation("Upload cleanup removed {Count} abandoned upload(s).", removed);
        }

        return removed;
    }

    private async Task<long> QuotaBytesAsync(string ownerId, CancellationToken ct)
    {
        var configured = await db.Users.Where(u => u.Id == ownerId).Select(u => u.StorageQuotaBytes).FirstOrDefaultAsync(ct);
        return QuotaPolicy.Effective(configured, _options.UserQuotaBytes);
    }

    private async Task<long> UsedBytesAsync(string ownerId, CancellationToken ct) =>
        await db.Files.Where(f => f.OwnerId == ownerId).SumAsync(f => (long?)f.SizeBytes, ct) ?? 0;

    private Task<UploadSession?> FindSessionAsync(string ownerId, Guid uploadId, CancellationToken ct) =>
        db.UploadSessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == uploadId && s.OwnerId == ownerId, ct);

    private string SessionDirectory(Guid id) => Path.Combine(_tempRoot, id.ToString("N"));

    private string ChunkPath(Guid id, int index) => Path.Combine(SessionDirectory(id), $"{index:D6}.part");

    private static string FormatMegabytes(long bytes) => $"{bytes / (1024 * 1024)} MB";

    private void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Could not delete temporary upload file.");
        }
    }

    private void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Could not delete temporary upload directory.");
        }
    }
}
