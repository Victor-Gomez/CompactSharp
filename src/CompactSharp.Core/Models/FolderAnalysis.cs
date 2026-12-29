namespace CompactSharp.Core.Models;

/// <summary>Aggregate results of analysing a folder tree.</summary>
public sealed class FolderAnalysis
{
    public required string RootPath { get; init; }
    public required IReadOnlyList<FileEntry> Files { get; init; }

    public int FileCount => Files.Count;

    /// <summary>Total logical size of all files.</summary>
    public long TotalLogicalSize { get; init; }

    /// <summary>Total physical size on disk right now.</summary>
    public long TotalSizeOnDisk { get; init; }

    /// <summary>Number of files already WOF-compressed.</summary>
    public int CompressedFileCount { get; init; }

    /// <summary>Number of files that look worth compressing (not on the skip list, not already compressed).</summary>
    public int CompressibleFileCount { get; init; }

    /// <summary>Logical bytes of files that look worth compressing.</summary>
    public long CompressibleBytes { get; init; }

    /// <summary>Projected bytes reclaimable across all beneficial files (from content sampling).</summary>
    public long ProjectedSavings { get; init; }

    /// <summary>Cluster size of the volume, for reference.</summary>
    public long ClusterSize { get; init; }

    /// <summary>Current effective compression ratio (disk / logical), 1.0 means uncompressed.</summary>
    public double CurrentRatio => TotalLogicalSize == 0 ? 1.0 : (double)TotalSizeOnDisk / TotalLogicalSize;
}
