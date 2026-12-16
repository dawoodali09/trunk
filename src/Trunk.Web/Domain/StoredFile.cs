namespace Trunk.Web.Domain;

public enum FileKind
{
    Other = 0,
    Video = 1,
    Image = 2,
    Document = 3,
    Archive = 4,
}

public sealed class StoredFile
{
    public Guid Id { get; set; }

    public string OwnerId { get; set; } = string.Empty;

    public ApplicationUser? Owner { get; set; }

    /// <summary>Original file name (without any path), as shown to the user.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Lower-case extension including the leading dot, e.g. ".pdf".</summary>
    public string Extension { get; set; } = string.Empty;

    /// <summary>Server-derived MIME type; never taken from the client.</summary>
    public string ContentType { get; set; } = string.Empty;

    public FileKind Kind { get; set; }

    public long SizeBytes { get; set; }

    /// <summary>Opaque storage key; resolved only by <c>IFileStore</c>.</summary>
    public string StorageKey { get; set; } = string.Empty;

    public string Sha256 { get; set; } = string.Empty;

    public DateTime UploadedUtc { get; set; }

    /// <summary>Primary key of the row in the legacy <c>MediaFiles</c> table, when imported.</summary>
    public int? LegacyId { get; set; }

    /// <summary>Legacy relative path (e.g. "~/UploadMediaFiles/name.mp4") so old links keep working after import.</summary>
    public string? LegacyPath { get; set; }
}
