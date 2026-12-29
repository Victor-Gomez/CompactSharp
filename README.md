# CompactSharp

A modern, fast, and pretty **WinUI 3** app for Windows transparent file compression — a C#
re-imagining of [Compactor](https://github.com/Freaky/Compactor), with ideas borrowed from
[CompactGUI](https://github.com/IridiumIO/CompactGUI) and
[trash-compactor](https://github.com/me-when-the-uh/trash-compactor).

It uses the **Windows Overlay Filter (WOF)** to compress files *in place*: the files stay fully
usable by every application, they just take up less space on disk. Great for games, large
libraries, and rarely-changed data.

![Analysis view](docs/analysis.png)
![Results view](docs/results.png)

## Features

- **One-glance analysis** — file count, logical size, real size on disk, current ratio, how many
  files are already compressed, and projected savings. **Auto-analyzes** as soon as you pick a
  folder (the scan is cancellable), and you can also compress straight away without a prior scan.
- **Full content-sampling projection** — every eligible file is probed (through a fast Deflate gate)
  to *estimate* its savings, so the "Projected savings" figure is accurate rather than optimistic.
  No statistical sampling or extrapolation — each file is measured.
- **Always re-scans before acting** — Compress and Uncompress run a fresh scan immediately before
  the operation, so files added or changed since the last analysis are included and already-compressed
  files are re-checked against their current state.
- **Four algorithms** — XPRESS 4K / 8K / 16K and LZX, with plain-language speed/ratio guidance.
- **Editable exclude list** — a gitignore-style glob list (supports `*`, `?`, `[abc]`, `{a,b,c}`,
  all case-insensitive). Lines with a path separator (e.g. `*:\Windows*`) exclude locations; others
  (e.g. `*.jpg`, `*.m[24]v`) mark already-compressed file types. Edit it from the UI or reset to
  defaults.
- **Smart skipping**
  - Protected system paths (`*:\Windows*`, `*:\System Volume Information*`, `*:\$*`) are never touched.
  - The configurable already-compressed extension list above (jpg, mp4, zip, docx, …).
  - A **minimum-savings threshold** slider — only compress files projected to save at least *N%*.
- **Drive guard** — the target volume is checked up front; compression is blocked (with a clear
  explanation) on network, removable, optical and non-NTFS drives, where WOF can't work properly.
- **HDD mode** — serialises work onto a single worker to avoid head thrashing on spinning disks
  (SSD mode fans out across all cores).
- **Fast analysis** — a low-allocation `FileSystemEnumerable` walk (length + attributes come straight
  from the OS find data, no `FileInfo` per file), then one file-handle open per file that shares the
  WOF-state query, size-on-disk and compressibility sample. The sample is three small windows
  (start/middle/end) opened with `FILE_FLAG_SEQUENTIAL_SCAN`, and a **Shannon-entropy pre-gate** skips
  the expensive Deflate probe on already-dense data. Non-sampled files open with
  `FILE_READ_ATTRIBUTES` to sidestep antivirus on-read scanning, and probing fans out across cores
  (single-threaded under HDD mode to avoid seek thrashing). A **content-sampling toggle** trades the
  savings projection for maximum speed on very large trees.
- **Live progress** — per-file detail, real space-reclaimed tracking, **live throughput and ETA**,
  and Windows **taskbar progress**. Fully cancellable, and the display stays flicker-free (paths are
  middle-truncated and progress updates are throttled). The machine is kept awake during long runs.
- **On-demand elevation** — runs as `asInvoker`; if a run hits access-denied files, an inline
  **"Restart as administrator"** button relaunches elevated on the same folder via a UAC prompt.
- **Completion toasts** — a Windows notification when a long operation finishes, for when you've
  alt-tabbed away.
- **Session persistence** — remembers your last folder, recent folders, options, exclude list,
  chosen theme and window position between runs.
- **Keyboard shortcuts** — `Ctrl+O` browse · `F5` analyze · `Ctrl+Enter` compress · `Esc` cancel.
- **Uncompress** to restore any folder to plain storage.
- **Drag & drop** a folder, browse for one (with a recent-folders menu), open the current folder in
  Explorer, or pass a path on the command line (`CompactSharp.exe "D:\Games\SomeGame"`).
- **Fluent design** — Mica backdrop, custom title bar, responsive one/two-column layout, and a
  **theme toggle** (follow system · light · dark) in the title bar.

## How it works

Windows exposes transparent per-file compression through WOF. CompactSharp drives it directly via
`DeviceIoControl`:

| Operation   | Control code                     |
|-------------|----------------------------------|
| Compress    | `FSCTL_SET_EXTERNAL_BACKING`     |
| Query state | `FSCTL_GET_EXTERNAL_BACKING`     |
| Uncompress  | `FSCTL_DELETE_EXTERNAL_BACKING`  |

Compression is applied by writing a `WOF_EXTERNAL_INFO` + `FILE_PROVIDER_EXTERNAL_INFO_V1`
structure describing the chosen algorithm. WOF compression is read-only, so simply opening a
compressed file for **write** transparently rehydrates it — which is exactly how "Uncompress"
works. All the native calls use the modern `[LibraryImport]` source generator.

Real space reclaimed is measured two ways and reconciled: per-file `GetCompressedFileSize`, and the
volume's free-space delta (`GetDiskFreeSpaceEx`).

## Project layout

```
CompactSharp.sln
├─ src/CompactSharp.Core/            ← engine (no UI dependency, unit-testable)
│  ├─ Native/         NativeMethods (P/Invoke)
│  ├─ Compression/    CompressionAlgorithm, WofCompressor, CompressionService
│  ├─ Analysis/       FolderAnalyzer, SkipRules, Glob, CompressibilityEstimator,
│  │                  FileProbe, VolumeInspector
│  └─ Models/         FileEntry, FolderAnalysis, Progress/OperationResult
└─ src/CompactSharp/                 ← WinUI 3 app (MVVM, CommunityToolkit.Mvvm)
   ├─ App.xaml        MainWindow.xaml (host + Mica + title bar)
   ├─ Views/          MainView (the whole UI)
   ├─ ViewModels/     MainViewModel
   ├─ Services/       AppSettings, Elevation, Notifications, TaskbarProgress, PowerAwake
   ├─ Converters/     value converters
   └─ Styles/         Theme.xaml
```

## Requirements

- Windows 10 1809+ / Windows 11
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (or .NET 10 SDK to build)
- [Windows App Runtime 1.7](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads)
- An **NTFS** volume (WOF is not available on FAT/exFAT/ReFS)

No Visual Studio workload is required — the Windows App SDK comes in via NuGet.

## Build & run

```bash
dotnet build src/CompactSharp/CompactSharp.csproj -c Release -p:Platform=x64
```

Run the produced `CompactSharp.exe`, or:

```bash
dotnet run --project src/CompactSharp/CompactSharp.csproj -c Release -p:Platform=x64
```

To publish a self-contained, unpackaged build:

```bash
dotnet publish src/CompactSharp/CompactSharp.csproj -c Release -r win-x64 -p:Platform=x64
```

## Notes & tips

- The app runs as `asInvoker`; access-denied files are reported and skipped rather than failing the
  whole run. When that happens, use the inline **Restart as administrator** button to relaunch
  elevated on the same folder — no need to start elevated up front.
- Transparent compression needs a **local NTFS** volume. CompactSharp detects and blocks network,
  removable, optical and non-NTFS drives, explaining why in a banner.
- Compression is CPU-bound; LZX is the slowest to write but gives the best ratio. Reads stay cheap
  for every algorithm.
- Compressing files that change constantly (databases, active logs) is usually counter-productive —
  hence `*.log` sits on the default skip list.

## License

MIT (see headers / add a LICENSE file as you prefer).
