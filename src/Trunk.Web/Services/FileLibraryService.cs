using Trunk.Web.Data;
using Trunk.Web.Domain;
using Microsoft.EntityFrameworkCore;

namespace Trunk.Web.Services;

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => TotalCount == 0 ? 1 : (int)Math.Ceiling(TotalCount / (double)PageSize);

    public bool HasPrevious => Page > 1;

    public bool HasNext => Page < TotalPages;
}

/// <summary>All queries are scoped to the owner; there is no code path that reads another user's file.</summary>
public sealed class FileLibraryService(AppDbContext db, IFileStore store, ILogger<FileLibraryService> logger)
{
    public const int MaxPageSize = 100;

    public async Task<PagedResult<StoredFile>> ListAsync(string ownerId, FileQuery filter, int page, int pageSize, CancellationToken ct)
    {
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        page = Math.Max(1, page);
        filter = filter.Normalize();

        var query = db.Files.AsNoTracking().Where(f => f.OwnerId == ownerId);
        foreach (var term in filter.Terms)
        {
            // PostgreSQL LIKE is case-sensitive, so compare lower-cased on every provider.
            var pattern = FileQuery.LikeContains(term.ToLowerInvariant());
            query = query.Where(f => EF.Functions.Like(f.DisplayName.ToLower(), pattern, @"\"));
        }

        if (filter.Kind is { } kind)
        {
            query = query.Where(f => f.Kind == kind);
        }

        query = filter.Size switch
        {
            FileSizeRange.Small => query.Where(f => f.SizeBytes < FileQuery.SmallLimitBytes),
            FileSizeRange.Medium => query.Where(f => f.SizeBytes >= FileQuery.SmallLimitBytes && f.SizeBytes < FileQuery.LargeFromBytes),
            FileSizeRange.Large => query.Where(f => f.SizeBytes >= FileQuery.LargeFromBytes),
            _ => query,
        };

        if (filter.From is { } from)
        {
            var start = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            query = query.Where(f => f.UploadedUtc >= start);
        }

        if (filter.To is { } to && to < DateOnly.MaxValue)
        {
            var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            query = query.Where(f => f.UploadedUtc < end);
        }

        var total = await query.CountAsync(ct);
        var ordered = filter.Sort switch
        {
            FileSort.Oldest => query.OrderBy(f => f.UploadedUtc).ThenBy(f => f.Id),
            FileSort.Name => query.OrderBy(f => f.DisplayName).ThenBy(f => f.Id),
            FileSort.Largest => query.OrderByDescending(f => f.SizeBytes).ThenBy(f => f.Id),
            FileSort.Smallest => query.OrderBy(f => f.SizeBytes).ThenBy(f => f.Id),
            _ => query.OrderByDescending(f => f.UploadedUtc).ThenBy(f => f.Id),
        };
        var items = await ordered
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new PagedResult<StoredFile>(items, page, pageSize, total);
    }

    /// <summary>Number of the owner's files per kind, for the type filter.</summary>
    public async Task<IReadOnlyDictionary<FileKind, int>> CountByKindAsync(string ownerId, CancellationToken ct) =>
        await db.Files.Where(f => f.OwnerId == ownerId)
            .GroupBy(f => f.Kind)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, ct);

    public Task<StoredFile?> FindOwnedAsync(string ownerId, Guid id, CancellationToken ct) =>
        db.Files.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id && f.OwnerId == ownerId, ct);

    public Task<Guid?> FindOwnedByLegacyPathAsync(string ownerId, string legacyPath, CancellationToken ct) =>
        db.Files.Where(f => f.OwnerId == ownerId && f.LegacyPath == legacyPath).Select(f => (Guid?)f.Id).FirstOrDefaultAsync(ct);

    public async Task<long> UsedBytesAsync(string ownerId, CancellationToken ct) =>
        await db.Files.Where(f => f.OwnerId == ownerId).SumAsync(f => (long?)f.SizeBytes, ct) ?? 0;

    /// <summary>Effective quota in bytes for the user; 0 means unlimited.</summary>
    public async Task<long> QuotaBytesAsync(string ownerId, long systemDefault, CancellationToken ct)
    {
        var configured = await db.Users.Where(u => u.Id == ownerId).Select(u => u.StorageQuotaBytes).FirstOrDefaultAsync(ct);
        return QuotaPolicy.Effective(configured, systemDefault);
    }

    public async Task<bool> DeleteAsync(string ownerId, Guid id, CancellationToken ct)
    {
        var file = await db.Files.FirstOrDefaultAsync(f => f.Id == id && f.OwnerId == ownerId, ct);
        if (file is null)
        {
            return false;
        }

        db.Files.Remove(file);
        await db.SaveChangesAsync(ct);

        try
        {
            await store.DeleteAsync(file.StorageKey, ct);
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "File {FileId} was removed from the library but its content could not be deleted.", file.Id);
        }

        return true;
    }
}
