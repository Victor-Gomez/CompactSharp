using System.Globalization;

namespace CompactSharp.Core;

/// <summary>Formatting helpers for byte counts and ratios shared by UI and reporting.</summary>
public static class ByteSize
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB"];

    /// <summary>Formats a byte count as a human-readable string, e.g. "1.34 GB".</summary>
    public static string Format(long bytes)
    {
        if (bytes < 0)
        {
            return "-" + Format(-bytes);
        }

        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        string format = unit == 0 ? "0" : value >= 100 ? "0" : value >= 10 ? "0.0" : "0.00";
        return value.ToString(format, CultureInfo.CurrentCulture) + " " + Units[unit];
    }

    /// <summary>
    /// Formats a compression ratio (compressed / original), e.g. 0.04 for a file that is now 4% of
    /// its original size on disk. 1.00 means uncompressed; lower is better.
    /// </summary>
    public static string FormatRatio(double ratio)
    {
        if (ratio <= 0 || double.IsNaN(ratio) || double.IsInfinity(ratio))
        {
            return "—";
        }

        // Two decimals normally; a third for very dense results so they don't all read "0.00".
        return ratio.ToString(ratio < 0.1 ? "0.000" : "0.00", CultureInfo.CurrentCulture);
    }

    /// <summary>Formats a saved percentage from before/after sizes, e.g. "58%".</summary>
    public static string FormatSavedPercent(long before, long after)
    {
        if (before <= 0)
        {
            return "0%";
        }

        double pct = (before - after) / (double)before * 100.0;
        return pct.ToString("0", CultureInfo.CurrentCulture) + "%";
    }
}
