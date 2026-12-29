using CompactSharp.Core.Analysis;
using CompactSharp.Core.Compression;

namespace CompactSharp.Core.Models;

/// <summary>A single file discovered during analysis, with its measured sizes and state.</summary>
public sealed class FileEntry
{
    public required string FullPath { get; init; }
    public required string Extension { get; init; }

    /// <summary>Logical file length in bytes.</summary>
    public long LogicalSize { get; init; }

    /// <summary>Last-write timestamp in UTC ticks, used to validate cached incompressible entries.</summary>
    public long LastWriteUtcTicks { get; init; }

    /// <summary>Physical bytes occupied on disk (reflects existing compression).</summary>
    public long SizeOnDisk { get; set; }

    /// <summary>Current WOF compression state at the time of analysis.</summary>
    public WofState State { get; set; }

    /// <summary>Whether the extension is on the "already compressed" skip list.</summary>
    public bool IsLikelyIncompressible { get; init; }

    /// <summary>Sampled compressed/original ratio (lower = more compressible), or null if not probed.</summary>
    public double? EstimatedRatio { get; set; }

    /// <summary>Estimated on-disk size after compression, if a ratio was measured.</summary>
    public long? EstimatedSizeOnDisk { get; set; }

    /// <summary>Projected bytes reclaimable for this file (0 if unknown or non-beneficial).</summary>
    public long EstimatedSavings =>
        EstimatedSizeOnDisk is { } est && est < SizeOnDisk ? SizeOnDisk - est : 0;

    /// <summary>Estimated reduction percentage from the sampled ratio, or null if not probed.</summary>
    public double? EstimatedSavingsPercent => EstimatedRatio is { } r ? (1.0 - r) * 100.0 : null;

    public bool IsCompressed => State.IsCompressed;

    /// <summary>
    /// Whether compressing this file is worthwhile: not already compressed, not on the skip list,
    /// not cached as incompressible for <paramref name="algorithm"/>, and — when a sample exists —
    /// projected to save at least <paramref name="minSavingsPercent"/> (floored at 1%).
    /// </summary>
    public bool WouldBenefit(
        double minSavingsPercent,
        IncompressibleCache? cache = null,
        CompressionAlgorithm algorithm = CompressionAlgorithm.Xpress8K)
    {
        if (IsCompressed || IsLikelyIncompressible || LogicalSize <= 0)
        {
            return false;
        }

        if (cache is not null && cache.Contains(FullPath, LogicalSize, LastWriteUtcTicks, algorithm))
        {
            return false;
        }

        double effectiveMin = Math.Max(1.0, minSavingsPercent);
        return EstimatedSavingsPercent is not { } pct || pct >= effectiveMin;
    }
}
