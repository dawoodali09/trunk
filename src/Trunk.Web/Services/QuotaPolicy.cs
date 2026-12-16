namespace Trunk.Web.Services;

public static class QuotaPolicy
{
    /// <summary>Resolves a user's effective quota. <c>null</c> falls back to the system default; 0 means unlimited.</summary>
    public static long Effective(long? userQuotaBytes, long systemDefaultBytes) =>
        Math.Max(0, userQuotaBytes ?? systemDefaultBytes);

    public static string Format(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        string[] units = ["KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = -1;
        do
        {
            size /= 1024;
            unit++;
        }
        while (size >= 1024 && unit < units.Length - 1);

        // Matches the original UI: whole KB, one decimal for MB, two for GB and above.
        return unit switch
        {
            0 => $"{size:0} {units[unit]}",
            1 => $"{size:0.0} {units[unit]}",
            _ => $"{size:0.00} {units[unit]}",
        };
    }
}
