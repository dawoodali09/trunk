using Trunk.Web.Domain;

namespace Trunk.Web.Services;

public enum FileSort
{
    Newest = 0,
    Oldest = 1,
    Name = 2,
    Largest = 3,
    Smallest = 4,
}

public enum FileSizeRange
{
    Any = 0,
    Small = 1,
    Medium = 2,
    Large = 3,
}

/// <summary>Search and filter options for the file library, bound from the query string (<c>/files?q=&amp;kind=&amp;size=&amp;from=&amp;to=&amp;sort=</c>).</summary>
public sealed class FileQuery
{
    public const int MaxSearchLength = 100;
    public const int MaxTerms = 5;
    public const long SmallLimitBytes = 10L * 1024 * 1024;
    public const long LargeFromBytes = 100L * 1024 * 1024;

    public string? Q { get; set; }

    public FileKind? Kind { get; set; }

    public FileSizeRange Size { get; set; }

    /// <summary>Inclusive first upload day (UTC, matching the dates shown in the library).</summary>
    public DateOnly? From { get; set; }

    /// <summary>Inclusive last upload day (UTC).</summary>
    public DateOnly? To { get; set; }

    public FileSort Sort { get; set; }

    public bool IsFiltered => Q is not null || Kind is not null || Size != FileSizeRange.Any || From is not null || To is not null;

    /// <summary>Whitespace-separated words; a file must contain every one of them in its name.</summary>
    public IReadOnlyList<string> Terms =>
        Q is null ? [] : Q.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxTerms).ToList();

    /// <summary>Returns a cleaned copy: trims and bounds the search text, drops unknown enum values and orders the date range.</summary>
    public FileQuery Normalize()
    {
        var q = Q is null ? null : string.Join(' ', Q.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (q is { Length: > MaxSearchLength })
        {
            q = q[..MaxSearchLength].TrimEnd();
        }

        var (from, to) = From > To ? (To, From) : (From, To);
        return new FileQuery
        {
            Q = string.IsNullOrEmpty(q) ? null : q,
            Kind = Kind is { } k && Enum.IsDefined(k) ? k : null,
            Size = Enum.IsDefined(Size) ? Size : FileSizeRange.Any,
            From = from,
            To = to,
            Sort = Enum.IsDefined(Sort) ? Sort : FileSort.Newest,
        };
    }

    /// <summary>Query-string values for links that keep the current filters (pager, delete redirect).</summary>
    public Dictionary<string, string> ToRouteValues(int? page = null)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Q is not null)
        {
            values["q"] = Q;
        }

        if (Kind is { } kind)
        {
            values["kind"] = kind.ToString().ToLowerInvariant();
        }

        if (Size != FileSizeRange.Any)
        {
            values["size"] = Size.ToString().ToLowerInvariant();
        }

        if (From is { } from)
        {
            values["from"] = from.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        }

        if (To is { } to)
        {
            values["to"] = to.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        }

        if (Sort != FileSort.Newest)
        {
            values["sort"] = Sort.ToString().ToLowerInvariant();
        }

        if (page is > 1)
        {
            values["page"] = page.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return values;
    }

    /// <summary>Escapes LIKE wildcards so user input is matched literally on SQL Server and SQLite.</summary>
    public static string LikeContains(string term) =>
        "%" + term.Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal)
            .Replace("_", @"\_", StringComparison.Ordinal)
            .Replace("[", @"\[", StringComparison.Ordinal) + "%";
}
