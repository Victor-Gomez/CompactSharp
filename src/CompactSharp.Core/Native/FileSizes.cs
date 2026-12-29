using System.Runtime.InteropServices;

namespace CompactSharp.Core.Native;

/// <summary>Helpers for measuring real on-disk usage rather than logical file length.</summary>
public static class FileSizes
{
    /// <summary>
    /// Returns the physical size the file occupies on disk (its allocated size, rounded to the
    /// cluster boundary and reflecting any compression), via <c>GetCompressedFileSize</c>.
    /// Falls back to <paramref name="logicalSize"/> if the call fails.
    /// </summary>
    public static long GetSizeOnDisk(string path, long logicalSize)
    {
        uint low = NativeMethods.GetCompressedFileSize(path, out uint high);
        if (low == 0xFFFFFFFF)
        {
            int error = Marshal.GetLastPInvokeError();
            if (error != NativeMethods.ERROR_SUCCESS)
            {
                return logicalSize;
            }
        }

        return ((long)high << 32) | low;
    }

    /// <summary>The volume's free space (bytes) for the caller. Used to measure real space reclaimed.</summary>
    public static ulong GetFreeSpace(string anyPathOnVolume)
    {
        string? root = Path.GetPathRoot(Path.GetFullPath(anyPathOnVolume));
        if (string.IsNullOrEmpty(root))
        {
            return 0;
        }

        return NativeMethods.GetDiskFreeSpaceEx(root, out ulong freeToCaller, out _, out _)
            ? freeToCaller
            : 0;
    }

    /// <summary>The cluster (allocation unit) size in bytes for the volume containing the path.</summary>
    public static long GetClusterSize(string anyPathOnVolume)
    {
        string? root = Path.GetPathRoot(Path.GetFullPath(anyPathOnVolume));
        if (string.IsNullOrEmpty(root))
        {
            return 4096;
        }

        return NativeMethods.GetDiskFreeSpace(root, out uint sectorsPerCluster, out uint bytesPerSector, out _, out _)
            ? (long)sectorsPerCluster * bytesPerSector
            : 4096;
    }
}
