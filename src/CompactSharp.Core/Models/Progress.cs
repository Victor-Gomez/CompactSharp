namespace CompactSharp.Core.Models;

/// <summary>The phase a long-running operation is currently in.</summary>
public enum OperationPhase
{
    Idle,
    Analyzing,
    Compressing,
    Decompressing,
    Completed,
    Cancelled,
    Failed,
}

/// <summary>A progress snapshot pushed to the UI during analysis or (de)compression.</summary>
public sealed record OperationProgress
{
    public required OperationPhase Phase { get; init; }
    public int FilesProcessed { get; init; }
    public int TotalFiles { get; init; }
    public long BytesProcessed { get; init; }
    public long TotalBytes { get; init; }
    public string? CurrentFile { get; init; }

    /// <summary>Live bytes-on-disk reclaimed so far (may be negative mid-flight).</summary>
    public long BytesSaved { get; init; }

    public double FileFraction => TotalFiles == 0 ? 0 : (double)FilesProcessed / TotalFiles;
    public double ByteFraction => TotalBytes == 0 ? 0 : Math.Clamp((double)BytesProcessed / TotalBytes, 0, 1);
}

/// <summary>Final results of a compress/decompress run.</summary>
public sealed record OperationResult
{
    public required OperationPhase Phase { get; init; }
    public int FilesProcessed { get; init; }
    public int FilesSucceeded { get; init; }
    public int FilesSkipped { get; init; }
    public int FilesFailed { get; init; }

    /// <summary>Of the failures, how many were access-denied (elevation may resolve them).</summary>
    public int FilesAccessDenied { get; init; }

    public long SizeBefore { get; init; }
    public long SizeAfter { get; init; }
    public long SpaceSaved => SizeBefore - SizeAfter;
    public double Ratio => SizeBefore == 0 ? 1.0 : (double)SizeAfter / SizeBefore;
    public TimeSpan Elapsed { get; init; }
    public IReadOnlyList<string> Errors { get; init; } = [];
}
