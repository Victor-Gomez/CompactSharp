using System.Buffers;
using System.IO.Enumeration;
using CompactSharp.Core.Compression;
using CompactSharp.Core.Models;
using CompactSharp.Core.Native;

namespace CompactSharp.Core.Analysis;

/// <summary>File metadata captured cheaply from the directory enumeration (no extra stat).</summary>
internal readonly record struct RawFile(
    string FullPath, string Name, string Extension, long Length, FileAttributes Attributes, long LastWriteUtcTicks);

/// <summary>Walks a folder tree and measures each file's size and current compression state.</summary>
public sealed class FolderAnalyzer
{
    private const long MinCompressibleSize = 4096; // Files smaller than a cluster gain nothing.

    /// <summary>
    /// Enumerates <paramref name="rootPath"/> recursively and measures every file. Enumeration is a
    /// light metadata pass; per-file probing (open + WOF state + size + compressibility sample) runs
    /// in parallel. <paramref name="hddMode"/> serialises the probing to avoid seek thrashing on
    /// spinning disks; otherwise it fans out to keep a fast SSD's queue busy.
    /// </summary>
    public async Task<FolderAnalysis> AnalyzeAsync(
        string rootPath,
        SkipRules rules,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default,
        bool sampleCompressibility = true,
        double minSavingsPercent = 0,
        bool hddMode = false,
        IncompressibleCache? cache = null,
        CompressionAlgorithm algorithm = CompressionAlgorithm.Xpress8K)
    {
        // Enumeration is a cheap metadata pass; run it (and the probing) off the caller's thread.
        (List<RawFile> raw, long clusterSize) = await Task.Run(
            () => Enumerate(rootPath, rules, cancellationToken), cancellationToken).ConfigureAwait(false);

        int total = raw.Count;
        var entries = new FileEntry[total];

        if (total > 0)
        {
            await Task.Run(
                () => Probe(raw, entries, rules, clusterSize, sampleCompressibility, hddMode, cache, algorithm, progress, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }

        cache?.Save();

        var files = entries.Where(e => e is not null).ToList();

        long totalLogical = files.Sum(f => f.LogicalSize);
        long totalOnDisk = files.Sum(f => f.SizeOnDisk);
        int compressedCount = files.Count(f => f.IsCompressed);
        var compressible = files.Where(f => f.WouldBenefit(minSavingsPercent, cache, algorithm)).ToList();

        return new FolderAnalysis
        {
            RootPath = rootPath,
            Files = files,
            TotalLogicalSize = totalLogical,
            TotalSizeOnDisk = totalOnDisk,
            CompressedFileCount = compressedCount,
            CompressibleFileCount = compressible.Count,
            CompressibleBytes = compressible.Sum(f => f.LogicalSize),
            ProjectedSavings = compressible.Sum(f => f.EstimatedSavings),
            ClusterSize = clusterSize,
        };
    }

    private static (List<RawFile> Files, long ClusterSize) Enumerate(
        string rootPath, SkipRules rules, CancellationToken cancellationToken)
    {
        long clusterSize = FileSizes.GetClusterSize(rootPath);

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device,
        };

        // Project straight from the OS find data (length + attributes) with no per-file FileInfo
        // allocation and no extra stat syscall — markedly lighter than DirectoryInfo.EnumerateFiles.
        var enumerable = new FileSystemEnumerable<RawFile>(
            rootPath,
            (ref FileSystemEntry entry) => new RawFile(
                entry.ToFullPath(),
                entry.FileName.ToString(),
                Path.GetExtension(entry.FileName).ToString(),
                entry.Length,
                entry.Attributes,
                entry.LastWriteTimeUtc.UtcTicks),
            options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory,
        };

        var raw = new List<RawFile>(1024);
        foreach (RawFile file in enumerable)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!rules.IsPathExcluded(file.FullPath))
            {
                raw.Add(file);
            }
        }

        return (raw, clusterSize);
    }

    private static void Probe(
        List<RawFile> raw,
        FileEntry[] entries,
        SkipRules rules,
        long clusterSize,
        bool sampleCompressibility,
        bool hddMode,
        IncompressibleCache? cache,
        CompressionAlgorithm algorithm,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        int total = raw.Count;
        // Probing is dominated by open + read latency, so fan out past the core count to keep a fast
        // SSD's queue busy; serialise on HDDs where concurrent reads cause seek thrashing.
        int dop = hddMode ? 1 : Math.Clamp(Environment.ProcessorCount * 2, 4, 32);

        int processed = 0;
        long lastReport = 0; // throttles UI progress to ~15/sec regardless of core count

        var parallel = new ParallelOptions
        {
            CancellationToken = cancellationToken,
            MaxDegreeOfParallelism = dop,
        };

        Parallel.For(0, total, parallel, i =>
        {
            RawFile file = raw[i];
            try
            {
                bool skip = rules.IsIncompressible(file.Name) || file.Length < MinCompressibleSize;
                bool cachedSkip = cache is not null && cache.Contains(file.FullPath, file.Length, file.LastWriteUtcTicks, algorithm);
                bool wantSample = sampleCompressibility && !skip && !cachedSkip;

                IoProbeResult io = FileProbe.InspectIo(
                    file.FullPath, file.Length, file.Attributes, wantSample, clusterSize);

                double? ratio = null;
                long? estimated = null;
                if (io.SampleBuffer is not null)
                {
                    (ratio, estimated) = FileProbe.Estimate(
                        io.SampleBuffer.AsSpan(0, io.SampleLength), file.Length, clusterSize);
                    ArrayPool<byte>.Shared.Return(io.SampleBuffer);
                }

                entries[i] = new FileEntry
                {
                    FullPath = file.FullPath,
                    Extension = file.Extension,
                    LogicalSize = file.Length,
                    LastWriteUtcTicks = file.LastWriteUtcTicks,
                    SizeOnDisk = io.SizeOnDisk,
                    State = io.State,
                    IsLikelyIncompressible = skip,
                    EstimatedRatio = ratio,
                    EstimatedSizeOnDisk = estimated,
                };
            }
            catch
            {
                // Unreadable file — record a zero-size placeholder so counts line up.
                entries[i] = new FileEntry
                {
                    FullPath = file.FullPath,
                    Extension = file.Extension,
                    LogicalSize = 0,
                    SizeOnDisk = 0,
                    State = default,
                    IsLikelyIncompressible = true,
                };
            }

            int done = Interlocked.Increment(ref processed);
            if (progress is not null && ProgressThrottle.ShouldReport(ref lastReport, done, total))
            {
                progress.Report(new OperationProgress
                {
                    Phase = OperationPhase.Analyzing,
                    FilesProcessed = done,
                    TotalFiles = total,
                    CurrentFile = file.FullPath,
                });
            }
        });
    }
}
