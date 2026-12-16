using System.Text;

namespace Trunk.Web.LegacyImport;

/// <summary>One row of the legacy <c>MediaFiles</c> table as exported to CSV.</summary>
public sealed record LegacyRow(int Line, int? MediaId, string? FileName, long? FileSizeKb, string? FilePath);

/// <summary>
/// Reads the legacy manifest: RFC 4180 CSV with a header row containing <c>mediaid, filename, filesize, filepath</c>
/// (any order, case-insensitive, extra columns ignored). Empty values and the literal <c>NULL</c> are treated as missing.
/// </summary>
public static class LegacyManifest
{
    public static readonly IReadOnlyList<string> RequiredColumns = ["mediaid", "filename", "filesize", "filepath"];

    public static IReadOnlyList<LegacyRow> Read(TextReader reader)
    {
        using var records = ReadRecords(reader).GetEnumerator();
        if (!records.MoveNext())
        {
            throw new FormatException("The manifest is empty; expected a header row: " + string.Join(",", RequiredColumns));
        }

        var header = records.Current.Fields.Select(h => h.Trim().TrimStart('\uFEFF')).ToList();
        var index = RequiredColumns.ToDictionary(c => c, c => header.FindIndex(h => string.Equals(h, c, StringComparison.OrdinalIgnoreCase)));
        var missing = index.Where(kv => kv.Value < 0).Select(kv => kv.Key).ToList();
        if (missing.Count > 0)
        {
            throw new FormatException($"The manifest header is missing column(s): {string.Join(", ", missing)}. Found: {string.Join(", ", header)}.");
        }

        var rows = new List<LegacyRow>();
        while (records.MoveNext())
        {
            var (line, fields) = records.Current;
            if (fields.Count == 1 && string.IsNullOrWhiteSpace(fields[0]))
            {
                continue;
            }

            string? Field(string name) => index[name] < fields.Count ? Clean(fields[index[name]]) : null;
            rows.Add(new LegacyRow(
                line,
                int.TryParse(Field("mediaid"), out var id) ? id : null,
                Field("filename"),
                long.TryParse(Field("filesize"), out var kb) ? kb : null,
                Field("filepath")));
        }

        return rows;
    }

    private static string? Clean(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Length == 0 || trimmed.Equals("NULL", StringComparison.OrdinalIgnoreCase) ? null : trimmed;
    }

    private static IEnumerable<(int Line, List<string> Fields)> ReadRecords(TextReader reader)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var line = 1;
        var recordLine = 1;
        var any = false;

        int c;
        while ((c = reader.Read()) != -1)
        {
            any = true;
            var ch = (char)c;
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (reader.Peek() == '"')
                    {
                        reader.Read();
                        field.Append('"');
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    if (ch == '\n')
                    {
                        line++;
                    }

                    field.Append(ch);
                }

                continue;
            }

            switch (ch)
            {
                case '"':
                    inQuotes = true;
                    break;
                case ',':
                    fields.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    fields.Add(field.ToString());
                    field.Clear();
                    yield return (recordLine, fields);
                    fields = [];
                    any = false;
                    line++;
                    recordLine = line;
                    break;
                default:
                    field.Append(ch);
                    break;
            }
        }

        if (inQuotes)
        {
            throw new FormatException($"Unterminated quoted field starting on line {recordLine}.");
        }

        if (any)
        {
            fields.Add(field.ToString());
            yield return (recordLine, fields);
        }
    }
}
