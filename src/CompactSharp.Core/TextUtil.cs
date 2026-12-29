namespace CompactSharp.Core;

/// <summary>Small string helpers for presenting paths without letting them drive UI layout.</summary>
public static class TextUtil
{
    /// <summary>
    /// Truncates <paramref name="value"/> to at most <paramref name="maxLength"/> characters,
    /// keeping the start and end and inserting an ellipsis in the middle — so a long path stays
    /// recognisable (drive + leaf) while never exceeding a fixed width.
    /// </summary>
    public static string TruncateMiddle(string? value, int maxLength = 90)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
        {
            return value ?? string.Empty;
        }

        if (maxLength <= 1)
        {
            return "…";
        }

        int keep = maxLength - 1;      // one char for the ellipsis
        int head = (keep + 1) / 2;     // bias the head slightly longer
        int tail = keep - head;
        return string.Concat(value.AsSpan(0, head), "…", value.AsSpan(value.Length - tail, tail));
    }
}
