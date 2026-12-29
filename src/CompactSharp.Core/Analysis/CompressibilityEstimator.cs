using System.IO.Compression;

namespace CompactSharp.Core.Analysis;

/// <summary>
/// Predicts how compressible a file is from a small sample of its bytes, so obviously
/// incompressible files (already-packed data, encrypted blobs) can be skipped before spending
/// CPU on a full WOF pass. The sample is read once by <see cref="FileProbe"/> and passed in.
/// </summary>
public static class CompressibilityEstimator
{
    /// <summary>Size of one sampling window.</summary>
    public const int WindowSize = 8 * 1024;

    /// <summary>Number of windows sampled (start / middle / end) for larger files.</summary>
    public const int MaxWindows = 3;

    /// <summary>Total sampling budget in bytes.</summary>
    public const int SampleSize = WindowSize * MaxWindows;

    /// <summary>
    /// Shannon entropy (bits/byte) at or above which data is treated as already-compressed or
    /// encrypted and cannot be shrunk further — so we skip the (much pricier) Deflate probe.
    /// Random/packed data sits at ~7.99; ordinary compressible text is well below 7.
    /// </summary>
    private const double IncompressibleEntropyBitsPerByte = 7.9;

    /// <summary>Ratio reported for data judged incompressible by the entropy gate (slightly &gt;1,
    /// so it is correctly treated as "won't benefit" without a Deflate pass).</summary>
    private const double IncompressibleRatio = 1.02;

    /// <summary>
    /// Returns an estimated compressed/original ratio in roughly [0, 1] (lower = more compressible)
    /// for a sample, or <c>null</c> if the sample is empty. High-entropy samples short-circuit to an
    /// incompressible verdict; only ambiguous data pays for a fast Deflate probe.
    /// </summary>
    public static double? EstimateRatioFromSample(ReadOnlySpan<byte> sample)
    {
        if (sample.IsEmpty)
        {
            return null;
        }

        // Cheap entropy gate first: a byte-histogram scan is ~10-20x faster per byte than Deflate,
        // and near-maximal entropy means Deflate would only confirm the data can't shrink.
        if (ShannonEntropyBitsPerByte(sample) >= IncompressibleEntropyBitsPerByte)
        {
            return IncompressibleRatio;
        }

        using var output = new MemoryStream(sample.Length / 2 + 64);
        using (var deflate = new DeflateStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            deflate.Write(sample);
        }

        return (double)output.Length / sample.Length;
    }

    /// <summary>Shannon entropy of a byte sample in bits per byte (0..8).</summary>
    private static double ShannonEntropyBitsPerByte(ReadOnlySpan<byte> data)
    {
        Span<int> counts = stackalloc int[256];
        foreach (byte b in data)
        {
            counts[b]++;
        }

        double length = data.Length;
        double entropy = 0.0;
        foreach (int count in counts)
        {
            if (count == 0)
            {
                continue;
            }

            double p = count / length;
            entropy -= p * Math.Log2(p);
        }

        return entropy;
    }

    /// <summary>Estimated physical size after compression, rounded up to the cluster boundary.</summary>
    public static long EstimatedSizeOnDisk(long logicalSize, double ratio, long clusterSize)
    {
        long estimated = (long)Math.Ceiling(logicalSize * Math.Clamp(ratio, 0.02, 1.0));
        if (clusterSize <= 0)
        {
            return estimated;
        }

        return (estimated + clusterSize - 1) / clusterSize * clusterSize;
    }
}
