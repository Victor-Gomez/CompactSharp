using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CompactSharp.Core;
using CompactSharp.Core.Analysis;
using CompactSharp.Core.Compression;
using CompactSharp.Core.Models;
using CompactSharp.Services;
using Microsoft.UI.Xaml;

namespace CompactSharp.ViewModels;

/// <summary>Backing view model for the main window: analysis, compression and progress state.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly FolderAnalyzer _analyzer = new();
    private readonly CompressionService _service = new();
    private readonly IncompressibleCache _incompressibleCache;
    private readonly AppSettings _settings;
    private readonly System.Diagnostics.Stopwatch _opWatch = new();
    private CancellationTokenSource? _cts;
    private Task? _activeOperation;
    private int _operationId;
    private int _loadId;
    private FolderAnalysis? _analysis;
    private bool _loaded;

    public MainViewModel()
    {
        Algorithms = CompressionAlgorithmInfo.All;
        _settings = AppSettings.Load();
        _incompressibleCache = IncompressibleCache.LoadDefault();

        // Apply persisted options.
        _selectedAlgorithm = Algorithms.FirstOrDefault(a => a.Algorithm == _settings.Algorithm)
            ?? Algorithms.First(a => a.Algorithm == CompressionAlgorithm.Xpress8K);
        SkipIncompressible = _settings.SkipIncompressible;
        SkipTinyFiles = _settings.SkipTinyFiles;
        HddMode = _settings.HddMode;
        EstimateSavings = _settings.EstimateSavings;
        MinSavingsPercent = _settings.MinSavingsPercent;
        ExcludePatterns = _settings.ExcludePatterns is { Count: > 0 }
            ? [.. _settings.ExcludePatterns]
            : [.. SkipRules.DefaultPatterns];
        ThemeMode = ParseTheme(_settings.Theme);

        foreach (string folder in _settings.RecentFolders.Where(Directory.Exists))
        {
            RecentFolders.Add(folder);
        }

        _loaded = true; // guards against saving during initial property application
    }

    /// <summary>Recently opened folders, most-recent first.</summary>
    public ObservableCollection<string> RecentFolders { get; } = [];

    /// <summary>Editable gitignore-style exclude patterns (glob).</summary>
    public List<string> ExcludePatterns { get; private set; } = [];

    public bool HasRecentFolders => RecentFolders.Count > 0;

    private void SaveSettings()
    {
        if (!_loaded || SelectedAlgorithm is null)
        {
            return;
        }

        _settings.Algorithm = SelectedAlgorithm.Algorithm;
        _settings.SkipIncompressible = SkipIncompressible;
        _settings.SkipTinyFiles = SkipTinyFiles;
        _settings.HddMode = HddMode;
        _settings.EstimateSavings = EstimateSavings;
        _settings.MinSavingsPercent = MinSavingsPercent;
        _settings.LastFolder = SelectedFolder;
        _settings.RecentFolders = [.. RecentFolders];
        _settings.ExcludePatterns = [.. ExcludePatterns];
        _settings.Theme = ThemeMode.ToString();
        _settings.Save();
    }

    public string? LastFolder => _settings.LastFolder;

    /// <summary>Persists the window's placement (called by the window on close).</summary>
    public void SaveWindowPlacement(WindowPlacement.Placement p)
    {
        _settings.WindowX = p.Left;
        _settings.WindowY = p.Top;
        _settings.WindowWidth = p.Width;
        _settings.WindowHeight = p.Height;
        _settings.WindowMaximized = p.Maximized;
        _settings.Save();
    }

    /// <summary>The saved placement, or null if none/invalid has been stored yet.</summary>
    public WindowPlacement.Placement? SavedPlacement =>
        _settings.WindowWidth >= 720 && _settings.WindowHeight >= 560
            && _settings.WindowX != int.MinValue && _settings.WindowY != int.MinValue
            ? new WindowPlacement.Placement(
                _settings.WindowX, _settings.WindowY, _settings.WindowWidth,
                _settings.WindowHeight, _settings.WindowMaximized)
            : null;

    /// <summary>Updates the exclude patterns (from the editor dialog) and persists.</summary>
    public void UpdateExcludePatterns(IEnumerable<string> patterns)
    {
        ExcludePatterns = patterns.Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        SaveSettings();
    }

    // --- Theme ---

    /// <summary>Current UI theme: Default (follow system), Light or Dark. Cycled by the title-bar button.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeGlyph))]
    [NotifyPropertyChangedFor(nameof(ThemeTooltip))]
    public partial ElementTheme ThemeMode { get; set; } = ElementTheme.Default;

    /// <summary>Segoe Fluent icon for the current theme (sun / moon / system).</summary>
    public string ThemeGlyph => ThemeMode switch
    {
        ElementTheme.Light => "", // Brightness (sun)
        ElementTheme.Dark => "",  // QuietHours (moon)
        _ => "",                  // TVMonitor (follow system)
    };

    public string ThemeTooltip => ThemeMode switch
    {
        ElementTheme.Light => "Theme: Light (click for Dark)",
        ElementTheme.Dark => "Theme: Dark (click to follow system)",
        _ => "Theme: System (click for Light)",
    };

    /// <summary>Advances the theme System -> Light -> Dark -> System and persists the choice.</summary>
    public void CycleTheme()
    {
        ThemeMode = ThemeMode switch
        {
            ElementTheme.Default => ElementTheme.Light,
            ElementTheme.Light => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        SaveSettings();
    }

    private static ElementTheme ParseTheme(string? value) =>
        Enum.TryParse(value, out ElementTheme t) ? t : ElementTheme.Default;

    // --- Selection & options ---

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolder))]
    [NotifyPropertyChangedFor(nameof(SelectedFolderDisplay))]
    [NotifyPropertyChangedFor(nameof(ShowVolumeWarning))]
    [NotifyCanExecuteChangedFor(nameof(AnalyzeCommand))]
    public partial string? SelectedFolder { get; set; }

    public bool HasFolder => !string.IsNullOrEmpty(SelectedFolder);

    /// <summary>Length-capped folder path for display, so a long path can't stretch the layout.</summary>
    public string SelectedFolderDisplay => TextUtil.TruncateMiddle(SelectedFolder, 100);

    // --- Volume support (WOF needs a local NTFS drive) ---

    /// <summary>Whether the selected folder's drive can host transparent compression.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowVolumeWarning))]
    [NotifyCanExecuteChangedFor(nameof(CompressCommand))]
    public partial bool IsVolumeSupported { get; set; } = true;

    /// <summary>Explains why the current drive is unsupported (shown in an InfoBar).</summary>
    [ObservableProperty]
    public partial string VolumeWarning { get; set; } = string.Empty;

    public bool ShowVolumeWarning => HasFolder && !IsVolumeSupported;

    public IReadOnlyList<CompressionAlgorithmInfo> Algorithms { get; }

    private CompressionAlgorithmInfo _selectedAlgorithm;

    public CompressionAlgorithmInfo SelectedAlgorithm
    {
        get => _selectedAlgorithm;
        set
        {
            if (value is null || EqualityComparer<CompressionAlgorithmInfo>.Default.Equals(_selectedAlgorithm, value))
            {
                return;
            }

            SetProperty(ref _selectedAlgorithm, value);
            RefreshCompressibleSummary();
            SaveSettings();
        }
    }

    [ObservableProperty]
    public partial bool SkipIncompressible { get; set; } = true;

    [ObservableProperty]
    public partial bool SkipTinyFiles { get; set; } = true;

    [ObservableProperty]
    public partial bool HddMode { get; set; }

    /// <summary>Sample file contents during analysis to project savings. Turn off for faster scans of huge trees.</summary>
    [ObservableProperty]
    public partial bool EstimateSavings { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MinSavingsText))]
    public partial double MinSavingsPercent { get; set; } = 15;

    public string MinSavingsText => $"Only compress files projected to save at least {MinSavingsPercent:0}%";

    partial void OnMinSavingsPercentChanged(double value)
    {
        RefreshCompressibleSummary();
        SaveSettings();
    }

    partial void OnSkipIncompressibleChanged(bool value) => SaveSettings();
    partial void OnSkipTinyFilesChanged(bool value) => SaveSettings();
    partial void OnHddModeChanged(bool value) => SaveSettings();
    partial void OnEstimateSavingsChanged(bool value) => SaveSettings();

    // --- Busy / phase ---

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(AnalyzeCommand))]
    [NotifyCanExecuteChangedFor(nameof(CompressCommand))]
    [NotifyCanExecuteChangedFor(nameof(DecompressCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    public partial bool IsBusy { get; set; }

    public bool IsIdle => !IsBusy;

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = "Select a folder to begin.";

    /// <summary>Whether the app is already running elevated.</summary>
    public bool IsElevated { get; } = Elevation.IsElevated;

    /// <summary>Set when the last run hit access-denied files that elevation could resolve.</summary>
    [ObservableProperty]
    public partial bool NeedsElevation { get; set; }

    // --- Progress ---

    [ObservableProperty]
    public partial bool ShowProgress { get; set; }

    [ObservableProperty]
    public partial bool IsIndeterminate { get; set; }

    [ObservableProperty]
    public partial double ProgressValue { get; set; }

    [ObservableProperty]
    public partial string ProgressTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ProgressDetail { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ProgressCurrentFile { get; set; } = string.Empty;

    /// <summary>Live throughput and estimated time remaining, e.g. "42.1 MB/s · ~1m 20s left".</summary>
    [ObservableProperty]
    public partial string ProgressEta { get; set; } = string.Empty;

    // --- Analysis summary ---

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnalysis))]
    [NotifyCanExecuteChangedFor(nameof(CompressCommand))]
    [NotifyCanExecuteChangedFor(nameof(DecompressCommand))]
    public partial bool HasAnalysisFlag { get; set; }

    public bool HasAnalysis => HasAnalysisFlag;

    [ObservableProperty] public partial string SummaryFileCount { get; set; } = "—";
    [ObservableProperty] public partial string SummaryLogicalSize { get; set; } = "—";
    [ObservableProperty] public partial string SummaryDiskSize { get; set; } = "—";
    [ObservableProperty] public partial string SummaryCompressedCount { get; set; } = "—";
    [ObservableProperty] public partial string SummaryCompressibleSize { get; set; } = "—";
    [ObservableProperty] public partial string SummaryProjectedSavings { get; set; } = "—";
    [ObservableProperty] public partial string SummaryCurrentRatio { get; set; } = "—";

    private int _compressibleCount;

    // --- Result ---

    [ObservableProperty]
    public partial bool ShowResult { get; set; }

    [ObservableProperty] public partial string ResultTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string ResultSpaceSaved { get; set; } = string.Empty;
    [ObservableProperty] public partial string ResultRatio { get; set; } = string.Empty;
    [ObservableProperty] public partial string ResultPercent { get; set; } = string.Empty;
    [ObservableProperty] public partial string ResultDetail { get; set; } = string.Empty;
    [ObservableProperty] public partial bool ResultHadErrors { get; set; }
    public ObservableCollection<string> ResultErrors { get; } = [];

    // --- Commands ---

    [RelayCommand(CanExecute = nameof(CanAnalyze))]
    private Task AnalyzeAsync()
    {
        if (SelectedFolder is null)
        {
            return Task.CompletedTask;
        }

        Task op = RunAnalyzeAsync();
        _activeOperation = op;
        return op;
    }

    private async Task RunAnalyzeAsync()
    {
        if (SelectedFolder is null)
        {
            return;
        }

        using var cts = new CancellationTokenSource();
        int opId = BeginOperation("Analyzing folder…", indeterminate: false, cts);
        var progress = new Progress<OperationProgress>(p => OnProgress(p, opId));

        try
        {
            FolderAnalysis analysis = await AnalyzeCoreAsync(EstimateSavings, progress, cts.Token);
            if (opId != _operationId)
            {
                return;
            }

            _analysis = analysis;
            ApplyAnalysis(analysis);
            StatusMessage = $"Analyzed {analysis.FileCount:N0} files.";
        }
        catch (OperationCanceledException)
        {
            if (opId == _operationId)
            {
                StatusMessage = "Analysis cancelled.";
            }
        }
        catch (Exception ex)
        {
            if (opId == _operationId)
            {
                StatusMessage = $"Analysis failed: {ex.Message}";
            }
        }
        finally
        {
            EndOperation(opId, cts);
        }
    }

    private bool CanAnalyze() => HasFolder && !IsBusy;

    private Task<FolderAnalysis> AnalyzeCoreAsync(bool sample, IProgress<OperationProgress> progress, CancellationToken ct)
    {
        // Path exclusions (Windows, System Volume Information, $…) always apply for safety;
        // the extension skip list is only honoured when the toggle is on.
        SkipRules userRules = SkipRules.FromPatterns(ExcludePatterns);
        SkipRules rules = SkipIncompressible ? userRules : userRules.PathExcludesOnly();
        return _analyzer.AnalyzeAsync(
            SelectedFolder!, rules, progress, ct,
            sampleCompressibility: sample, minSavingsPercent: MinSavingsPercent, hddMode: HddMode,
            cache: _incompressibleCache,
            algorithm: SelectedAlgorithm?.Algorithm ?? CompressionAlgorithm.Xpress8K);
    }

    [RelayCommand(CanExecute = nameof(CanCompress))]
    private Task CompressAsync() => RunAsync(compress: true);

    [RelayCommand(CanExecute = nameof(CanDecompress))]
    private Task DecompressAsync() => RunAsync(compress: false);

    // A folder is enough to act — no prior analysis required; RunAsync scans inline if needed.
    // Compression additionally requires a local NTFS drive.
    private bool CanCompress() => HasFolder && !IsBusy && IsVolumeSupported;

    private bool CanDecompress() => HasFolder && !IsBusy;

    private Task RunAsync(bool compress)
    {
        if (SelectedFolder is null)
        {
            return Task.CompletedTask;
        }

        Task op = RunCompressionAsync(compress);
        _activeOperation = op;
        return op;
    }

    private async Task RunCompressionAsync(bool compress)
    {
        if (SelectedFolder is null)
        {
            return;
        }

        using var cts = new CancellationTokenSource();
        int opId = BeginOperation(compress ? "Compressing…" : "Uncompressing…", indeterminate: false, cts);
        ShowResult = false;
        var progress = new Progress<OperationProgress>(p => OnProgress(p, opId));

        // Always re-scan immediately before the operation so newly-added or changed files are
        // included and already-compressed files are re-checked against the current state. Compress
        // samples content (when the estimate toggle is on) so the min-savings filter is accurate;
        // decompress needs no sampling since ratios are irrelevant when restoring.
        try
        {
            ProgressTitle = "Scanning folder…";
            FolderAnalysis analysis = await AnalyzeCoreAsync(sample: compress && EstimateSavings, progress, cts.Token);
            if (opId != _operationId)
            {
                return;
            }

            _analysis = analysis;
            ApplyAnalysis(analysis);
        }
        catch (OperationCanceledException)
        {
            if (opId == _operationId)
            {
                StatusMessage = "Cancelled.";
            }

            EndOperation(opId, cts);
            return;
        }

        var options = new CompressionOptions
        {
            Algorithm = SelectedAlgorithm?.Algorithm ?? CompressionAlgorithm.Xpress8K,
            SkipIncompressible = SkipIncompressible,
            SkipTinyFiles = SkipTinyFiles,
            MinimumSavingsPercent = MinSavingsPercent,
            HddMode = HddMode,
        };

        try
        {
            OperationResult result = compress
                ? await _service.CompressAsync(_analysis, options, progress, cts.Token, _incompressibleCache)
                : await _service.DecompressAsync(_analysis, options, progress, cts.Token);

            if (opId != _operationId)
            {
                return;
            }

            // Sizes on the in-memory model were updated in place; refresh the summary and list.
            RecomputeAnalysisTotals();
            ApplyAnalysis(_analysis);
            ApplyResult(result, compress);
            StatusMessage = result.Phase == OperationPhase.Cancelled
                ? "Operation cancelled."
                : compress ? "Compression complete." : "Uncompress complete.";

            // Notify for longer jobs the user may have alt-tabbed away from.
            if (result.Phase == OperationPhase.Completed && result.Elapsed.TotalSeconds >= 8)
            {
                string verb = compress ? "Compression complete" : "Uncompress complete";
                string saved = compress
                    ? $"Saved {ByteSize.Format(result.SpaceSaved)} ({ByteSize.FormatSavedPercent(result.SizeBefore, result.SizeAfter)}) in {FormatDuration(result.Elapsed.TotalSeconds)}"
                    : $"Restored {result.FilesSucceeded:N0} files in {FormatDuration(result.Elapsed.TotalSeconds)}";
                Notifications.Show(verb, saved);
            }
        }
        catch (Exception ex)
        {
            if (opId == _operationId)
            {
                StatusMessage = $"Operation failed: {ex.Message}";
            }
        }
        finally
        {
            EndOperation(opId, cts);
        }
    }

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel()
    {
        _cts?.Cancel();
        StatusMessage = "Cancelling…";
    }

    // --- Public API used by the view ---

    /// <summary>Cancels any in-flight operation and persists the incompressible cache on exit.</summary>
    public void Shutdown()
    {
        _cts?.Cancel();
        _incompressibleCache.Save();
    }

    public async Task LoadFolderAsync(string path, bool autoAnalyze = true)
    {
        int loadId = Interlocked.Increment(ref _loadId);

        // Cancel any in-flight operation and invalidate its id so stale progress/results
        // from the previously selected folder can't overwrite the new folder's state.
        Interlocked.Increment(ref _operationId);
        _cts?.Cancel();
        Task? previous = _activeOperation;

        SelectedFolder = path;
        _analysis = null;
        HasAnalysisFlag = false;
        ShowResult = false;
        ResetSummaries();
        StatusMessage = autoAnalyze ? "Folder selected." : "Folder selected. Click Analyze to scan.";

        // Check the drive up front so we can warn (and block compression) before doing any work.
        VolumeSupport volume = VolumeInspector.Inspect(path);
        IsVolumeSupported = volume.IsSupported;
        VolumeWarning = volume.IsSupported ? string.Empty : volume.Reason;

        // Record in the recent-folders list (most recent first, de-duplicated, capped).
        for (int i = RecentFolders.Count - 1; i >= 0; i--)
        {
            if (string.Equals(RecentFolders[i], path, StringComparison.OrdinalIgnoreCase))
            {
                RecentFolders.RemoveAt(i);
            }
        }

        RecentFolders.Insert(0, path);
        while (RecentFolders.Count > AppSettings.MaxRecent)
        {
            RecentFolders.RemoveAt(RecentFolders.Count - 1);
        }

        OnPropertyChanged(nameof(HasRecentFolders));
        SaveSettings();

        CompressCommand.NotifyCanExecuteChanged();
        DecompressCommand.NotifyCanExecuteChanged();

        if (!autoAnalyze)
        {
            IsBusy = false;
            ShowProgress = false;
            _opWatch.Stop();
            PowerAwake.Restore();
            return;
        }

        if (previous is not null)
        {
            try
            {
                await previous;
            }
            catch
            {
                // Previous operation already handles its own errors/cancellation.
            }
        }

        // Skip if a newer folder selection superseded this one while waiting.
        if (loadId != _loadId)
        {
            return;
        }

        // Start analysis right away; the progress card's Cancel button stops it if needed.
        await AnalyzeAsync();
    }

    private void ResetSummaries()
    {
        _compressibleCount = 0;
        SummaryFileCount = SummaryLogicalSize = SummaryDiskSize = "—";
        SummaryCompressedCount = SummaryCompressibleSize = SummaryProjectedSavings = SummaryCurrentRatio = "—";
    }

    // --- Helpers ---

    private int BeginOperation(string title, bool indeterminate, CancellationTokenSource cts)
    {
        int opId = Interlocked.Increment(ref _operationId);
        _cts = cts;
        IsBusy = true;
        ShowProgress = true;
        NeedsElevation = false;
        IsIndeterminate = indeterminate;
        ProgressValue = 0;
        ProgressTitle = title;
        ProgressDetail = string.Empty;
        ProgressCurrentFile = string.Empty;
        ProgressEta = string.Empty;
        _opWatch.Restart();
        PowerAwake.Prevent();
        return opId;
    }

    private void EndOperation(int opId, CancellationTokenSource cts)
    {
        if (ReferenceEquals(_cts, cts))
        {
            _cts = null;
        }

        if (opId == _operationId)
        {
            IsBusy = false;
            ShowProgress = false;
            _opWatch.Stop();
            PowerAwake.Restore();
        }
    }

    private static string FormatDuration(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
        {
            return "—";
        }

        var t = TimeSpan.FromSeconds(seconds);
        if (t.TotalHours >= 1)
        {
            return $"{(int)t.TotalHours}h {t.Minutes}m";
        }

        return t.TotalMinutes >= 1 ? $"{t.Minutes}m {t.Seconds}s" : $"{t.Seconds}s";
    }

    private void OnProgress(OperationProgress p, int opId)
    {
        if (opId != _operationId)
        {
            return;
        }

        ProgressValue = p.Phase == OperationPhase.Analyzing ? p.FileFraction * 100 : p.ByteFraction * 100;
        ProgressTitle = p.Phase switch
        {
            OperationPhase.Analyzing => "Analyzing folder…",
            OperationPhase.Compressing => "Compressing…",
            OperationPhase.Decompressing => "Uncompressing…",
            _ => ProgressTitle,
        };

        string actionLabel = p.Phase == OperationPhase.Decompressing ? "restored" : "saved";
        ProgressDetail = p.Phase == OperationPhase.Analyzing
            ? $"{p.FilesProcessed:N0} / {p.TotalFiles:N0} files"
            : $"{p.FilesProcessed:N0} / {p.TotalFiles:N0} files  ·  {ByteSize.Format(p.BytesProcessed)} / {ByteSize.Format(p.TotalBytes)}"
              + (p.BytesSaved > 0 ? $"  ·  {actionLabel} {ByteSize.Format(p.BytesSaved)}" : string.Empty);

        if (!string.IsNullOrEmpty(p.CurrentFile))
        {
            ProgressCurrentFile = TextUtil.TruncateMiddle(Path.GetFileName(p.CurrentFile), 80);
        }

        double elapsed = _opWatch.Elapsed.TotalSeconds;
        if (elapsed >= 0.75)
        {
            if (p.Phase == OperationPhase.Analyzing)
            {
                double rate = p.FilesProcessed / elapsed; // files per second
                int remaining = Math.Max(0, p.TotalFiles - p.FilesProcessed);
                ProgressEta = rate > 0
                    ? $"{rate:N0} files/s  ·  ~{FormatDuration(remaining / rate)} left"
                    : string.Empty;
            }
            else
            {
                double rate = p.BytesProcessed / elapsed; // bytes per second
                long remaining = Math.Max(0, p.TotalBytes - p.BytesProcessed);
                ProgressEta = rate > 0
                    ? $"{ByteSize.Format((long)rate)}/s  ·  ~{FormatDuration(remaining / rate)} left"
                    : string.Empty;
            }
        }
    }

    private void ApplyAnalysis(FolderAnalysis analysis)
    {
        SummaryFileCount = $"{analysis.FileCount:N0}";
        SummaryLogicalSize = ByteSize.Format(analysis.TotalLogicalSize);
        SummaryDiskSize = ByteSize.Format(analysis.TotalSizeOnDisk);
        SummaryCompressedCount = $"{analysis.CompressedFileCount:N0}";
        SummaryCurrentRatio = ByteSize.FormatRatio(analysis.CurrentRatio);
        RefreshCompressibleSummary();

        HasAnalysisFlag = true;
        CompressCommand.NotifyCanExecuteChanged();
        DecompressCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Recomputes compressible counts/savings for the current savings threshold, live.</summary>
    private void RefreshCompressibleSummary()
    {
        if (_analysis is null)
        {
            _compressibleCount = 0;
            return;
        }

        CompressionAlgorithm algorithm = SelectedAlgorithm?.Algorithm ?? CompressionAlgorithm.Xpress8K;
        var beneficial = _analysis.Files.Where(f => f.WouldBenefit(MinSavingsPercent, _incompressibleCache, algorithm)).ToList();
        _compressibleCount = beneficial.Count;
        SummaryCompressibleSize = ByteSize.Format(beneficial.Sum(f => f.LogicalSize));
        SummaryProjectedSavings = EstimateSavings
            ? ByteSize.Format(beneficial.Sum(f => f.EstimatedSavings))
            : "—";
        CompressCommand.NotifyCanExecuteChanged();
    }

    private void RecomputeAnalysisTotals()
    {
        if (_analysis is null)
        {
            return;
        }

        var files = _analysis.Files;
        _analysis = new FolderAnalysis
        {
            RootPath = _analysis.RootPath,
            Files = files,
            TotalLogicalSize = files.Sum(f => f.LogicalSize),
            TotalSizeOnDisk = files.Sum(f => f.SizeOnDisk),
            CompressedFileCount = files.Count(f => f.IsCompressed),
            CompressibleFileCount = files.Count(f => !f.IsLikelyIncompressible && !f.IsCompressed),
            CompressibleBytes = files.Where(f => !f.IsLikelyIncompressible && !f.IsCompressed).Sum(f => f.LogicalSize),
            ClusterSize = _analysis.ClusterSize,
        };
    }

    private void ApplyResult(OperationResult result, bool compress)
    {
        ShowResult = true;
        ResultTitle = compress ? "Compression results" : "Uncompress results";
        ResultSpaceSaved = ByteSize.Format(Math.Abs(result.SpaceSaved));
        ResultRatio = ByteSize.FormatRatio(result.Ratio);
        ResultPercent = ByteSize.FormatSavedPercent(result.SizeBefore, result.SizeAfter);
        ResultDetail =
            $"{result.FilesSucceeded:N0} changed · {result.FilesSkipped:N0} skipped · {result.FilesFailed:N0} failed · {result.Elapsed.TotalSeconds:0.0}s";

        // Offer elevation only when it could actually help and we aren't already elevated.
        NeedsElevation = !IsElevated && result.FilesAccessDenied > 0;

        ResultErrors.Clear();
        foreach (string error in result.Errors.Take(50))
        {
            ResultErrors.Add(error);
        }

        ResultHadErrors = ResultErrors.Count > 0;
    }
}
