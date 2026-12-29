using System.Buffers;
using CompactSharp.Core.Compression;
using CompactSharp.Core.Native;
using Microsoft.Win32.SafeHandles;

namespace CompactSharp.Core.Analysis;

/// <summary>
/// The I/O-side measurements for one file: its WOF state, size on disk, and (for candidates) a
/// raw compressibility sample. The <see cref="SampleBuffer"/> is rented from the shared pool and
/// <b>must be returned</b> by the consumer once the estimate has been computed.
/// </summary>
internal readonly record struct IoProbeResult(
    WofState State, long SizeOnDisk, byte[]? SampleBuffer, int SampleLength);

/// <summary>
/// Splits per-file inspection into an I/O phase (open handle, read WOF state + size + a raw sample)
/// and a CPU phase (estimate the ratio from that sample). Keeping them separate lets the analyzer
/// run blocking I/O and CPU-bound estimation on independent stages.
/// </summary>
internal static class FileProbe
{
    /// <summary>I/O phase: a single handle open reads WOF state, size on disk, and — for candidate
    /// files — a compressibility sample into a pooled buffer.</summary>
    public static IoProbeResult InspectIo(
        string path, long logicalSize, FileAttributes attributes, bool wantSample, long clusterSize)
    {
        // Only pay for a data-read open (which can trigger AV scanning) when we intend to sample.
        // Hint the cache manager for a one-shot scan so sampled pages are evicted behind us.
        uint access = wantSample ? NativeMethods.GENERIC_READ : NativeMethods.FILE_READ_ATTRIBUTES;
        uint flags = wantSample ? NativeMethods.FILE_FLAG_SEQUENTIAL_SCAN : 0;
        SafeFileHandle handle = WofCompressor.OpenHandle(path, access, flags);
        if (handle.IsInvalid)
        {
            return new IoProbeResult(default, RoundUp(logicalSize, clusterSize), null, 0);
        }

        try
        {
            WofState state = WofCompressor.QueryState(handle);

            // A plain (non-compressed, non-sparse) file's on-disk size is exactly its logical size
            // rounded up to the cluster — no syscall needed. Only the rare special cases need the
            // authoritative (and pricier) GetCompressedFileSize.
            bool special = state.IsCompressed
                || (attributes & (FileAttributes.Compressed | FileAttributes.SparseFile)) != 0;
            long sizeOnDisk = special
                ? FileSizes.GetSizeOnDisk(path, logicalSize)
                : RoundUp(logicalSize, clusterSize);

            byte[]? buffer = null;
            int length = 0;
            if (wantSample && !state.IsCompressed && logicalSize > 0)
            {
                length = ReadSample(handle, logicalSize, out buffer);
            }

            return new IoProbeResult(state, sizeOnDisk, buffer, length);
        }
        finally
        {
            handle.Dispose();
        }
    }

    /// <summary>CPU phase: estimate the compressed/original ratio and on-disk size from a sample.</summary>
    public static (double? Ratio, long? EstimatedSizeOnDisk) Estimate(
        ReadOnlySpan<byte> sample, long logicalSize, long clusterSize)
    {
        if (sample.IsEmpty || CompressibilityEstimator.EstimateRatioFromSample(sample) is not { } ratio)
        {
            return (null, null);
        }

        return (ratio, CompressibilityEstimator.EstimatedSizeOnDisk(logicalSize, ratio, clusterSize));
    }

    /// <summary>
    /// Reads a compressibility sample into a pooled buffer. Small files are read whole; larger files
    /// are sampled at three windows (start / middle / end) so a compressible header over an
    /// incompressible body — or vice versa — doesn't skew the estimate. Returns bytes read.
    /// </summary>
    private static int ReadSample(SafeFileHandle handle, long logicalSize, out byte[] buffer)
    {
        const int window = CompressibilityEstimator.WindowSize;
        int budget = (int)Math.Min(CompressibilityEstimator.SampleSize, logicalSize);
        buffer = ArrayPool<byte>.Shared.Rent(budget);

        int filled = 0;
        if (logicalSize <= CompressibilityEstimator.SampleSize)
        {
            filled = RandomAccess.Read(handle, buffer.AsSpan(0, budget), 0);
        }
        else
        {
            Span<long> offsets = [0, logicalSize / 2, logicalSize - window];
            foreach (long offset in offsets)
            {
                if (filled + window > buffer.Length)
                {
                    break;
                }

                int got = RandomAccess.Read(handle, buffer.AsSpan(filled, window), offset);
                filled += got;
                if (got < window)
                {
                    break;
                }
            }
        }

        return filled;
    }

    private static long RoundUp(long size, long cluster)
    {
        if (cluster <= 0)
        {
            return size;
        }

        return (size + cluster - 1) / cluster * cluster;
    }
}
