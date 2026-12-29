using System.Collections.Concurrent;
using CompactSharp.Core.Analysis;
using CompactSharp.Core.Models;
using CompactSharp.Core.Native;

namespace CompactSharp.Core.Compression;

/// <summary>Options controlling a compress run.</summary>
public sealed record CompressionOptions
{
    public CompressionAlgorithm Algorithm { get; init; } = CompressionAlgorithm.Xpress8K;

    /// <summary>Skip files whose extension is already-compressed (jpg, mp4, zip, …).</summary>
    public bool SkipIncompressible { get; init; } = true;

    /// <summary>Skip files smaller than one cluster (they cannot shrink).</summary>
    public bool SkipTinyFiles { get; init; } = true;

    /// <summary>Only compress files projected (by content sampling) to save at least this percentage.</summary>
    public double MinimumSavingsPercent { get; init; } = 0;

    /// <summary>Serialize work onto a single worker to avoid head thrashing on spinning disks.</summary>
    public bool HddMode { get; init; }

    /// <summary>Degree of parallelism; defaults to the processor count (or 1 in HDD mode).</summary>
    public int? MaxDegreeOfParallelism { get; init; }

    internal int EffectiveParallelism =>
        HddMode ? 1 : MaxDegreeOfParallelism ?? Math.Max(2, Environment.ProcessorCount);
}

/// <summary>
/// Drives compression / decompression across a set of files with bounded parallelism,
/// throttled progress reporting and cancellation, and measures the real space reclaimed.
/// </summary>
public sealed class CompressionService
{
    /// <summary>Compresses the eligible files in <paramref name="analysis"/> with the given options.</summary>
    public Task<OperationResult> CompressAsync(
        FolderAnalysis analysis,
        CompressionOptions options,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default,
        IncompressibleCache? cache = null)
    {
        IEnumerable<FileEntry> targets = analysis.Files.Where(f =>
        {
            if (f.IsCompressed && f.State.Algorithm == options.Algorithm)
            {
                return false;
            }

            if (cache is not null && cache.Contains(f.FullPath, f.LogicalSize, f.LastWriteUtcTicks, options.Algorithm))
            {
                return false;
            }

            if (!options.SkipIncompressible)
            {
                if (f.LogicalSize <= 0)
                {
                    return false;
                }

                return f.EstimatedSavingsPercent is not { } pct || pct >= Math.Max(1.0, options.MinimumSavingsPercent);
            }

            return f.WouldBenefit(options.MinimumSavingsPercent);
        });

        return RunAsync(analysis.RootPath, targets, OperationPhase.Compressing,
            file => WofCompressor.Compress(file.FullPath, options.Algorithm, file.State), progress, options, cache, cancellationToken);
    }

    /// <summary>Removes WOF compression from every currently-compressed file under the root.</summary>
    public Task<OperationResult> DecompressAsync(
        FolderAnalysis analysis,
        CompressionOptions options,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        IEnumerable<FileEntry> targets = analysis.Files.Where(f => f.IsCompressed);
        return RunAsync(analysis.RootPath, targets, OperationPhase.Decompressing,
            file => WofCompressor.Decompress(file.FullPath, file.State), progress, options, cache: null, cancellationToken);
    }

    private static async Task<OperationResult> RunAsync(
        string rootPath,
        IEnumerable<FileEntry> targets,
        OperationPhase phase,
        Func<FileEntry, WofOperationResult> operation,
        IProgress<OperationProgress>? progress,
        CompressionOptions options,
        IncompressibleCache? cache,
        CancellationToken cancellationToken)
    {
        var files = targets.ToList();
        int total = files.Count;
        long totalBytes = files.Sum(f => f.LogicalSize);

        long sizeBefore = files.Sum(f => f.SizeOnDisk);
        var start = System.Diagnostics.Stopwatch.StartNew();

        int processed = 0, succeeded = 0, skipped = 0, failed = 0, accessDenied = 0;
        long bytesProcessed = 0, sizeAfterAccum = 0;
        long bytesSavedAccum = 0;
        long lastReport = 0;
        const long cacheFlushIntervalMs = 10_000;
        long nextCacheFlushTick = Environment.TickCount64 + cacheFlushIntervalMs;
        var errors = new ConcurrentBag<string>();

        var parallel = new ParallelOptions
        {
            CancellationToken = cancellationToken,
            MaxDegreeOfParallelism = options.EffectiveParallelism,
        };

        try
        {
            await Task.Run(() => Parallel.ForEach(files, parallel, file =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                long oldSize = file.SizeOnDisk;
                long newSize = oldSize;
                bool wasCompressed = file.IsCompressed;
                WofOperationResult result = operation(file);

                if (result.Succeeded)
                {
                    if (result.Status == WofOperationStatus.Success)
                    {
                        newSize = FileSizes.GetSizeOnDisk(file.FullPath, file.LogicalSize);
                        file.SizeOnDisk = newSize;
                        file.State = phase == OperationPhase.Compressing
                            ? new WofState(true, options.Algorithm)
                            : new WofState(false, null);

                        if (phase == OperationPhase.Compressing)
                        {
                            // Always enforce at least 1% savings, even when content sampling is off.
                            // Only roll back via Decompress if the file was previously uncompressed so
                            // we don't discard an existing compression from another algorithm.
                            bool belowMinimum = oldSize <= 0 || (oldSize - newSize) * 100.0 < oldSize;
                            if (belowMinimum && !wasCompressed)
                            {
                                WofOperationResult rollback = WofCompressor.Decompress(file.FullPath, file.State);
                                if (rollback.Succeeded)
                                {
                                    newSize = FileSizes.GetSizeOnDisk(file.FullPath, file.LogicalSize);
                                    file.SizeOnDisk = newSize;
                                    file.State = new WofState(false, null);
                                }

                                cache?.Record(file.FullPath, file.LogicalSize, file.LastWriteUtcTicks, options.Algorithm);
                                Interlocked.Increment(ref skipped);
                            }
                            else if (newSize >= oldSize)
                            {
                                cache?.Record(file.FullPath, file.LogicalSize, file.LastWriteUtcTicks, options.Algorithm);
                                Interlocked.Increment(ref succeeded);
                            }
                            else
                            {
                                cache?.Remove(file.FullPath, options.Algorithm);
                                Interlocked.Increment(ref succeeded);
                            }
                        }
                        else
                        {
                            Interlocked.Increment(ref succeeded);
                        }
                    }
                    else
                    {
                        Interlocked.Increment(ref skipped);
                    }
                }
                else
                {
                    if (result.Status == WofOperationStatus.NotBeneficial)
                    {
                        Interlocked.Increment(ref skipped);
                        if (phase == OperationPhase.Compressing)
                        {
                            cache?.Record(file.FullPath, file.LogicalSize, file.LastWriteUtcTicks, options.Algorithm);
                        }
                    }
                    else
                    {
                        Interlocked.Increment(ref failed);
                        if (result.Status == WofOperationStatus.AccessDenied)
                        {
                            Interlocked.Increment(ref accessDenied);
                        }

                        errors.Add($"{file.FullPath}: {WofCompressor.DescribeError(result)}");
                    }
                }

                long fileSaved = phase == OperationPhase.Compressing
                    ? Math.Max(0, oldSize - newSize)
                    : Math.Max(0, newSize - oldSize);

                if (fileSaved > 0)
                {
                    Interlocked.Add(ref bytesSavedAccum, fileSaved);
                }

                Interlocked.Add(ref sizeAfterAccum, newSize);
                long doneBytes = Interlocked.Add(ref bytesProcessed, file.LogicalSize);
                int done = Interlocked.Increment(ref processed);

                if (progress is not null && ProgressThrottle.ShouldReport(ref lastReport, done, total))
                {
                    progress.Report(new OperationProgress
                    {
                        Phase = phase,
                        FilesProcessed = done,
                        TotalFiles = total,
                        BytesProcessed = doneBytes,
                        TotalBytes = totalBytes,
                        CurrentFile = file.FullPath,
                        BytesSaved = Interlocked.Read(ref bytesSavedAccum),
                    });
                }

                // Periodically flush the incompressible cache during long runs so a crash,
                // reboot, or window close doesn't discard all recorded entries.
                if (phase == OperationPhase.Compressing && cache is not null)
                {
                    long now = Environment.TickCount64;
                    long scheduled = Volatile.Read(ref nextCacheFlushTick);
                    if (now >= scheduled &&
                        Interlocked.CompareExchange(ref nextCacheFlushTick, now + cacheFlushIntervalMs, scheduled) == scheduled)
                    {
                        cache.Save();
                    }
                }
            }), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            start.Stop();
            cache?.Save();
            return BuildResult(OperationPhase.Cancelled, rootPath, phase, sizeBefore,
                sizeAfterAccum, processed, succeeded, skipped, failed, accessDenied, errors, start.Elapsed);
        }

        start.Stop();
        cache?.Save();
        return BuildResult(OperationPhase.Completed, rootPath, phase, sizeBefore,
            sizeAfterAccum, processed, succeeded, skipped, failed, accessDenied, errors, start.Elapsed);
    }

    private static OperationResult BuildResult(
        OperationPhase finalPhase, string rootPath, OperationPhase workPhase,
        long sizeBefore, long sizeAfterAccum,
        int processed, int succeeded, int skipped, int failed, int accessDenied,
        ConcurrentBag<string> errors, TimeSpan elapsed)
    {
        return new OperationResult
        {
            Phase = finalPhase,
            FilesProcessed = processed,
            FilesSucceeded = succeeded,
            FilesSkipped = skipped,
            FilesFailed = failed,
            FilesAccessDenied = accessDenied,
            SizeBefore = sizeBefore,
            SizeAfter = Math.Max(0, sizeAfterAccum),
            Elapsed = elapsed,
            Errors = [.. errors.Take(200)],
        };
    }
}
