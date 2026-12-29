namespace CompactSharp.Core;

/// <summary>Rate-limits progress callbacks so parallel work can't flood the UI thread.</summary>
public static class ProgressThrottle
{
    /// <summary>Minimum gap between reports, in milliseconds (~15 updates/sec).</summary>
    public const long IntervalMs = 66;

    /// <summary>
    /// Returns true at most once per <see cref="IntervalMs"/> (and always on the final item).
    /// Thread-safe: only one caller wins the time slot via a compare-and-swap on
    /// <paramref name="lastReportTick"/>.
    /// </summary>
    public static bool ShouldReport(ref long lastReportTick, int done, int total)
    {
        if (done >= total)
        {
            return true;
        }

        long now = Environment.TickCount64;
        long prev = Interlocked.Read(ref lastReportTick);
        return now - prev >= IntervalMs
            && Interlocked.CompareExchange(ref lastReportTick, now, prev) == prev;
    }
}
