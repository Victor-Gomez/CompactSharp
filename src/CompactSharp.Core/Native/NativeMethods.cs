using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CompactSharp.Core.Native;

/// <summary>
/// Thin P/Invoke surface for the Win32 calls used to drive the Windows Overlay Filter (WOF)
/// transparent compression, plus the file-size and free-space helpers. Uses the
/// <see cref="LibraryImportAttribute"/> source generator (no reflection-based marshalling).
/// </summary>
internal static partial class NativeMethods
{
    // --- Desired access ---
    internal const uint GENERIC_READ = 0x80000000;
    internal const uint GENERIC_WRITE = 0x40000000;
    internal const uint FILE_READ_ATTRIBUTES = 0x0080;

    // --- Share mode ---
    internal const uint FILE_SHARE_READ = 0x00000001;
    internal const uint FILE_SHARE_WRITE = 0x00000002;
    internal const uint FILE_SHARE_DELETE = 0x00000004;

    // --- Creation disposition ---
    internal const uint OPEN_EXISTING = 3;

    // --- Flags ---
    internal const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    internal const uint FILE_FLAG_SEQUENTIAL_SCAN = 0x08000000;
    internal const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;

    internal static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    // --- FSCTL codes for WOF external backing ---
    // CTL_CODE(FILE_DEVICE_FILE_SYSTEM=9, function, METHOD_BUFFERED=0, FILE_ANY_ACCESS=0)
    internal const uint FSCTL_SET_EXTERNAL_BACKING = 0x9030C;
    internal const uint FSCTL_GET_EXTERNAL_BACKING = 0x90310;
    internal const uint FSCTL_DELETE_EXTERNAL_BACKING = 0x90314;

    // --- WOF constants ---
    internal const uint WOF_CURRENT_VERSION = 1;
    internal const uint WOF_PROVIDER_FILE = 2;
    internal const uint FILE_PROVIDER_CURRENT_VERSION = 1;

    // --- Common Win32 error codes we handle explicitly ---
    internal const int ERROR_SUCCESS = 0;
    internal const int ERROR_INVALID_FUNCTION = 1;
    internal const int ERROR_FILE_NOT_FOUND = 2;
    internal const int ERROR_ACCESS_DENIED = 5;
    internal const int ERROR_SHARING_VIOLATION = 32;
    internal const int ERROR_INVALID_PARAMETER = 87;
    internal const int ERROR_MORE_DATA = 234;
    internal const int ERROR_COMPRESSION_NOT_BENEFICIAL = 344; // 0x158
    internal const int ERROR_NOT_SUPPORTED = 50;
    internal const int ERROR_OBJECT_NOT_EXTERNALLY_BACKED = 342; // 0x156

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true,
        StringMarshalling = StringMarshalling.Utf16)]
    internal static partial SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        ReadOnlySpan<byte> lpInBuffer,
        uint nInBufferSize,
        Span<byte> lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [LibraryImport("kernel32.dll", EntryPoint = "GetCompressedFileSizeW", SetLastError = true,
        StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint GetCompressedFileSize(string lpFileName, out uint lpFileSizeHigh);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ReadFile(
        SafeFileHandle hFile,
        byte[] lpBuffer,
        uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead,
        IntPtr lpOverlapped);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", SetLastError = true,
        StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetDiskFreeSpaceEx(
        string lpDirectoryName,
        out ulong lpFreeBytesAvailableToCaller,
        out ulong lpTotalNumberOfBytes,
        out ulong lpTotalNumberOfFreeBytes);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceW", SetLastError = true,
        StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetDiskFreeSpace(
        string lpRootPathName,
        out uint lpSectorsPerCluster,
        out uint lpBytesPerSector,
        out uint lpNumberOfFreeClusters,
        out uint lpTotalNumberOfClusters);
}
