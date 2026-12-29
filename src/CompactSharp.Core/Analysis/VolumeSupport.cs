using System.IO;

namespace CompactSharp.Core.Analysis;

/// <summary>Why a volume can or cannot host WOF transparent compression.</summary>
public enum VolumeSupportKind
{
    /// <summary>A local, fixed NTFS volume — WOF works.</summary>
    Supported,

    /// <summary>A network location or mapped network drive — WOF is not applied by the local filter.</summary>
    Network,

    /// <summary>Removable media (USB stick, SD card, external drive presented as removable).</summary>
    Removable,

    /// <summary>An optical drive (CD/DVD/Blu-ray) — read-only.</summary>
    Optical,

    /// <summary>A local volume whose filesystem is not NTFS (e.g. FAT32, exFAT, ReFS) — WOF requires NTFS.</summary>
    WrongFileSystem,

    /// <summary>The volume could not be inspected (path missing, not ready).</summary>
    Unknown,
}

/// <summary>
/// The result of inspecting the volume that hosts a path, to decide whether WOF transparent
/// compression can be applied there.
/// </summary>
public sealed record VolumeSupport(VolumeSupportKind Kind, string? FileSystem, string Reason)
{
    /// <summary>True only for a local, fixed NTFS volume.</summary>
    public bool IsSupported => Kind == VolumeSupportKind.Supported;
}

/// <summary>
/// Determines whether the volume behind a path can host WOF transparent compression.
/// WOF requires a local fixed NTFS volume; network, removable, optical and non-NTFS volumes
/// cannot be compressed (or the compression would not behave transparently).
/// </summary>
public static class VolumeInspector
{
    public static VolumeSupport Inspect(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new VolumeSupport(VolumeSupportKind.Unknown, null, "No folder is selected.");
        }

        // UNC paths (\\server\share) and DFS have no drive letter; DriveInfo can't inspect them.
        // They are always remote as far as the local WOF filter is concerned.
        if (IsUncPath(path))
        {
            return new VolumeSupport(
                VolumeSupportKind.Network, null,
                "This is a network location. Transparent compression only works on a local NTFS drive.");
        }

        DriveInfo drive;
        try
        {
            drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!);
        }
        catch (Exception)
        {
            return new VolumeSupport(
                VolumeSupportKind.Unknown, null,
                "The drive for this folder could not be inspected.");
        }

        switch (drive.DriveType)
        {
            case DriveType.Network:
                return new VolumeSupport(
                    VolumeSupportKind.Network, SafeFormat(drive),
                    "This is a mapped network drive. Transparent compression only works on a local NTFS drive.");
            case DriveType.Removable:
                return new VolumeSupport(
                    VolumeSupportKind.Removable, SafeFormat(drive),
                    "This is a removable drive. Transparent compression is only reliable on a fixed, local NTFS drive.");
            case DriveType.CDRom:
                return new VolumeSupport(
                    VolumeSupportKind.Optical, SafeFormat(drive),
                    "This is an optical drive and is read-only.");
            case DriveType.Fixed:
                break;
            default:
                return new VolumeSupport(
                    VolumeSupportKind.Unknown, SafeFormat(drive),
                    "This drive type is not supported for transparent compression.");
        }

        string? fs = SafeFormat(drive);
        if (fs is null)
        {
            return new VolumeSupport(
                VolumeSupportKind.Unknown, null,
                "The drive is not ready or its filesystem could not be determined.");
        }

        if (!string.Equals(fs, "NTFS", StringComparison.OrdinalIgnoreCase))
        {
            return new VolumeSupport(
                VolumeSupportKind.WrongFileSystem, fs,
                $"This drive is formatted as {fs}. Transparent compression requires an NTFS drive.");
        }

        return new VolumeSupport(VolumeSupportKind.Supported, fs, "Local NTFS drive.");
    }

    private static bool IsUncPath(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            return full.StartsWith(@"\\", StringComparison.Ordinal);
        }
        catch
        {
            return path.StartsWith(@"\\", StringComparison.Ordinal);
        }
    }

    private static string? SafeFormat(DriveInfo drive)
    {
        try
        {
            return drive.IsReady ? drive.DriveFormat : null;
        }
        catch
        {
            return null;
        }
    }
}
