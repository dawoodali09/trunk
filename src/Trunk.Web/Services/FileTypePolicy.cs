using System.Collections.Frozen;
using Trunk.Web.Domain;

namespace Trunk.Web.Services;

/// <summary>
/// Classifies uploads by extension. Any file type may be uploaded (D-024); known types get a server-chosen
/// content type and kind, and unknown types are stored as download-only <c>application/octet-stream</c>.
/// MIME types are never trusted from the client.
/// </summary>
public static class FileTypePolicy
{
    public sealed record FileTypeInfo(FileKind Kind, string ContentType, bool InlineSafe);

    private static readonly FrozenDictionary<string, FileTypeInfo> Types = new Dictionary<string, FileTypeInfo>(StringComparer.OrdinalIgnoreCase)
    {
        [".mp4"] = new(FileKind.Video, "video/mp4", true),
        [".webm"] = new(FileKind.Video, "video/webm", true),
        [".mov"] = new(FileKind.Video, "video/quicktime", true),
        [".avi"] = new(FileKind.Video, "video/x-msvideo", false),
        [".wmv"] = new(FileKind.Video, "video/x-ms-wmv", false),
        [".mkv"] = new(FileKind.Video, "video/x-matroska", false),
        [".flv"] = new(FileKind.Video, "video/x-flv", false),

        [".jpg"] = new(FileKind.Image, "image/jpeg", true),
        [".jpeg"] = new(FileKind.Image, "image/jpeg", true),
        [".png"] = new(FileKind.Image, "image/png", true),
        [".gif"] = new(FileKind.Image, "image/gif", true),
        [".bmp"] = new(FileKind.Image, "image/bmp", true),
        [".webp"] = new(FileKind.Image, "image/webp", true),

        [".pdf"] = new(FileKind.Document, "application/pdf", true),
        [".doc"] = new(FileKind.Document, "application/msword", false),
        [".docx"] = new(FileKind.Document, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", false),
        [".xls"] = new(FileKind.Document, "application/vnd.ms-excel", false),
        [".xlsx"] = new(FileKind.Document, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", false),
        [".ppt"] = new(FileKind.Document, "application/vnd.ms-powerpoint", false),
        [".pptx"] = new(FileKind.Document, "application/vnd.openxmlformats-officedocument.presentationml.presentation", false),
        [".txt"] = new(FileKind.Document, "text/plain; charset=utf-8", false),
        [".csv"] = new(FileKind.Document, "text/csv; charset=utf-8", false),
        [".md"] = new(FileKind.Document, "text/markdown; charset=utf-8", false),
        [".rtf"] = new(FileKind.Document, "application/rtf", false),
        [".odt"] = new(FileKind.Document, "application/vnd.oasis.opendocument.text", false),
        [".ods"] = new(FileKind.Document, "application/vnd.oasis.opendocument.spreadsheet", false),
        [".odp"] = new(FileKind.Document, "application/vnd.oasis.opendocument.presentation", false),

        [".zip"] = new(FileKind.Archive, "application/zip", false),
        [".rar"] = new(FileKind.Archive, "application/vnd.rar", false),
        [".7z"] = new(FileKind.Archive, "application/x-7z-compressed", false),
        [".tar"] = new(FileKind.Archive, "application/x-tar", false),
        [".gz"] = new(FileKind.Archive, "application/gzip", false),
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>Extensions for one kind, upper-case without the dot (e.g. "MP4"), for display.</summary>
    public static IReadOnlyList<string> DisplayExtensions(FileKind kind) =>
        Types.Where(t => t.Value.Kind == kind).Select(t => t.Key.TrimStart('.').ToUpperInvariant()).ToList();

    public static bool TryGet(string? extension, out FileTypeInfo info)
    {
        if (!string.IsNullOrEmpty(extension) && Types.TryGetValue(extension, out var found))
        {
            info = found;
            return true;
        }

        info = new FileTypeInfo(FileKind.Other, "application/octet-stream", false);
        return false;
    }

    /// <summary>Strips any client-supplied path, control characters and surrounding whitespace, and bounds the length.</summary>
    public static string SanitizeDisplayName(string? fileName)
    {
        var name = (fileName ?? string.Empty).Replace('\\', '/');
        var slash = name.LastIndexOf('/');
        if (slash >= 0)
        {
            name = name[(slash + 1)..];
        }

        name = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim().Trim('.').Trim();

        if (name.Length > 200)
        {
            var ext = Path.GetExtension(name);
            name = ext.Length is > 0 and <= 16
                ? name[..(200 - ext.Length)] + ext
                : name[..200];
        }

        return name.Length == 0 ? "file" : name;
    }

    public static string NormalizeExtension(string? fileName) =>
        Path.GetExtension(SanitizeDisplayName(fileName)).ToLowerInvariant();
}
