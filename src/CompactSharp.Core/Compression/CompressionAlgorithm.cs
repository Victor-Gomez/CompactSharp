namespace CompactSharp.Core.Compression;

/// <summary>
/// The transparent-compression algorithms exposed by the Windows Overlay Filter (WOF).
/// These map directly onto the <c>FILE_PROVIDER_COMPRESSION_*</c> constants and are the
/// same set that <c>compact.exe /EXE:</c> offers.
/// </summary>
public enum CompressionAlgorithm
{
    /// <summary>XPRESS with a 4 KiB chunk size. Fastest, lowest ratio. compact.exe default.</summary>
    Xpress4K = 0,

    /// <summary>LZX. Slowest to compress but the best ratio; decompression stays cheap.</summary>
    Lzx = 1,

    /// <summary>XPRESS with an 8 KiB chunk size. A good speed/ratio balance.</summary>
    Xpress8K = 2,

    /// <summary>XPRESS with a 16 KiB chunk size. Better ratio than 8K, still fast.</summary>
    Xpress16K = 3,
}

/// <summary>Human-facing metadata describing each algorithm for the UI.</summary>
public sealed record CompressionAlgorithmInfo(
    CompressionAlgorithm Algorithm,
    string DisplayName,
    string ShortName,
    string Description,
    string SpeedHint,
    string RatioHint)
{
    /// <summary>All algorithms, ordered from fastest to best-ratio, for presentation.</summary>
    public static IReadOnlyList<CompressionAlgorithmInfo> All { get; } =
    [
        new(CompressionAlgorithm.Xpress4K, "XPRESS 4K", "4K",
            "Fastest algorithm with the lightest CPU cost. The Windows default — ideal for files you touch often.",
            "Very fast", "Good"),
        new(CompressionAlgorithm.Xpress8K, "XPRESS 8K", "8K",
            "Larger chunks than 4K for a better ratio at almost the same speed. A solid all-round choice.",
            "Fast", "Better"),
        new(CompressionAlgorithm.Xpress16K, "XPRESS 16K", "16K",
            "The best XPRESS ratio while keeping reads inexpensive. Great for games and large libraries.",
            "Fast", "Great"),
        new(CompressionAlgorithm.Lzx, "LZX", "LZX",
            "Highest compression ratio. Slower to write but reads stay cheap — best for archival or rarely-changed data.",
            "Slower", "Best"),
    ];

    public static CompressionAlgorithmInfo For(CompressionAlgorithm algorithm) =>
        All.FirstOrDefault(a => a.Algorithm == algorithm) ?? All[1];
}
