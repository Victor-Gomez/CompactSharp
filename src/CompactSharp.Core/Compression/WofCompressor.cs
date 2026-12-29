using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using CompactSharp.Core.Native;
using Microsoft.Win32.SafeHandles;

namespace CompactSharp.Core.Compression;

/// <summary>The WOF compression state of a single file.</summary>
public readonly record struct WofState(bool IsCompressed, CompressionAlgorithm? Algorithm);

/// <summary>The outcome of a single-file compress/decompress attempt.</summary>
public enum WofOperationStatus
{
    Success,
    /// <summary>Already in the requested state — no work was needed.</summary>
    AlreadyInState,
    /// <summary>Windows determined compression would not save space (ERROR_COMPRESSION_NOT_BENEFICIAL).</summary>
    NotBeneficial,
    /// <summary>The file was locked by another process.</summary>
    SharingViolation,
    /// <summary>Access was denied (permissions, or a system/protected file).</summary>
    AccessDenied,
    /// <summary>The volume/file does not support WOF compression.</summary>
    NotSupported,
    /// <summary>Any other failure; see <see cref="WofOperationResult.ErrorCode"/>.</summary>
    Failed,
}

public readonly record struct WofOperationResult(WofOperationStatus Status, int ErrorCode = 0)
{
    public bool Succeeded => Status is WofOperationStatus.Success or WofOperationStatus.AlreadyInState;
}

/// <summary>
/// Applies, removes and queries Windows Overlay Filter transparent compression on individual files.
/// All members are stateless and thread-safe, so files can be processed in parallel.
/// </summary>
public static class WofCompressor
{
    // WOF_EXTERNAL_INFO (8) + FILE_PROVIDER_EXTERNAL_INFO_V1 (12) = 20 bytes.
    private const int ExternalInfoSize = 20;

    /// <summary>Queries whether a file is WOF-compressed and, if so, with which algorithm.</summary>
    public static WofState GetState(string path)
    {
        // A metadata-only open (FILE_READ_ATTRIBUTES) is enough for the query and avoids the
        // antivirus on-read scan that a data-read open would trigger.
        using SafeFileHandle handle = OpenFile(path, NativeMethods.FILE_READ_ATTRIBUTES, 0, out _);
        return handle.IsInvalid ? new WofState(false, null) : QueryState(handle);
    }

    /// <summary>Queries WOF state from an already-open handle (no additional open).</summary>
    internal static WofState QueryState(SafeFileHandle handle)
    {
        Span<byte> outBuffer = stackalloc byte[ExternalInfoSize];
        bool ok = NativeMethods.DeviceIoControl(
            handle,
            NativeMethods.FSCTL_GET_EXTERNAL_BACKING,
            ReadOnlySpan<byte>.Empty, 0,
            outBuffer, (uint)outBuffer.Length,
            out _, IntPtr.Zero);

        if (!ok)
        {
            // Not externally backed / not supported => simply "not compressed".
            return new WofState(false, null);
        }

        uint provider = BinaryPrimitives.ReadUInt32LittleEndian(outBuffer.Slice(4, 4));
        if (provider != NativeMethods.WOF_PROVIDER_FILE)
        {
            return new WofState(false, null);
        }

        uint algorithm = BinaryPrimitives.ReadUInt32LittleEndian(outBuffer.Slice(12, 4));
        return new WofState(true, (CompressionAlgorithm)algorithm);
    }

    /// <summary>Applies WOF compression with the given algorithm, compressing the file's existing data.</summary>
    public static WofOperationResult Compress(string path, CompressionAlgorithm algorithm) =>
        Compress(path, algorithm, GetState(path));

    /// <summary>
    /// Applies WOF compression using a caller-supplied <paramref name="currentState"/> to avoid
    /// an extra metadata handle open when the file's WOF state was just queried.
    /// </summary>
    public static WofOperationResult Compress(string path, CompressionAlgorithm algorithm, WofState currentState)
    {
        if (currentState.IsCompressed && currentState.Algorithm == algorithm)
        {
            return new WofOperationResult(WofOperationStatus.AlreadyInState);
        }

        using SafeFileHandle handle = OpenFile(
            path, NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE, 0, out int openError);
        if (handle.IsInvalid)
        {
            return Classify(openError);
        }

        // Re-applying a different algorithm requires clearing the current backing first.
        // Reuse the already-open write handle rather than reopening the file.
        if (currentState.IsCompressed)
        {
            WofOperationResult clear = DeleteExternalBacking(handle);
            if (!clear.Succeeded)
            {
                return clear;
            }
        }

        Span<byte> input = stackalloc byte[ExternalInfoSize];
        WriteExternalInfo(input, algorithm);
        bool ok = NativeMethods.DeviceIoControl(
            handle,
            NativeMethods.FSCTL_SET_EXTERNAL_BACKING,
            input, (uint)input.Length,
            Span<byte>.Empty, 0,
            out _, IntPtr.Zero);

        if (ok)
        {
            return new WofOperationResult(WofOperationStatus.Success);
        }

        return Classify(Marshal.GetLastPInvokeError());
    }

    /// <summary>Removes WOF compression, restoring the file to plain (uncompressed) storage.</summary>
    public static WofOperationResult Decompress(string path) =>
        Decompress(path, GetState(path));

    /// <summary>
    /// Removes WOF compression using a caller-supplied <paramref name="currentState"/> to avoid
    /// an extra metadata handle open when the file's WOF state was just queried.
    /// </summary>
    public static WofOperationResult Decompress(string path, WofState currentState)
    {
        if (!currentState.IsCompressed)
        {
            return new WofOperationResult(WofOperationStatus.AlreadyInState);
        }

        using SafeFileHandle handle = OpenFile(
            path, NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE, 0, out int openError);
        if (handle.IsInvalid)
        {
            return Classify(openError);
        }

        return DeleteExternalBacking(handle);
    }

    private static WofOperationResult DeleteExternalBacking(SafeFileHandle handle)
    {
        bool ok = NativeMethods.DeviceIoControl(
            handle,
            NativeMethods.FSCTL_DELETE_EXTERNAL_BACKING,
            ReadOnlySpan<byte>.Empty, 0,
            Span<byte>.Empty, 0,
            out _, IntPtr.Zero);

        if (ok)
        {
            return new WofOperationResult(WofOperationStatus.Success);
        }

        int error = Marshal.GetLastPInvokeError();
        if (error == NativeMethods.ERROR_OBJECT_NOT_EXTERNALLY_BACKED)
        {
            // WOF compression is read-only: opening the file with write access above already
            // rehydrated it, so the DELETE finds nothing backed. Since it *was* compressed on
            // entry, this is a genuine, completed decompression.
            return new WofOperationResult(WofOperationStatus.Success);
        }

        return Classify(error);
    }

    private static void WriteExternalInfo(Span<byte> span, CompressionAlgorithm algorithm)
    {
        // WOF_EXTERNAL_INFO
        BinaryPrimitives.WriteUInt32LittleEndian(span[..4], NativeMethods.WOF_CURRENT_VERSION);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(4, 4), NativeMethods.WOF_PROVIDER_FILE);
        // FILE_PROVIDER_EXTERNAL_INFO_V1
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(8, 4), NativeMethods.FILE_PROVIDER_CURRENT_VERSION);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(12, 4), (uint)algorithm);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(16, 4), 0); // Flags
    }

    /// <summary>Opens a handle with the given access for querying/sampling; caller disposes it.</summary>
    internal static SafeFileHandle OpenHandle(string path, uint access) => OpenFile(path, access, 0, out _);

    /// <summary>Opens a handle with additional flags (e.g. <c>FILE_FLAG_SEQUENTIAL_SCAN</c>).</summary>
    internal static SafeFileHandle OpenHandle(string path, uint access, uint extraFlags) =>
        OpenFile(path, access, extraFlags, out _);

    private static SafeFileHandle OpenFile(string path, uint access, uint extraFlags, out int errorCode)
    {
        SafeFileHandle handle = NativeMethods.CreateFile(
            path,
            access,
            NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE | NativeMethods.FILE_SHARE_DELETE,
            IntPtr.Zero,
            NativeMethods.OPEN_EXISTING,
            NativeMethods.FILE_ATTRIBUTE_NORMAL | NativeMethods.FILE_FLAG_BACKUP_SEMANTICS | extraFlags,
            IntPtr.Zero);
        errorCode = handle.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        return handle;
    }

    private static WofOperationResult Classify(int error) => error switch
    {
        NativeMethods.ERROR_SUCCESS => new WofOperationResult(WofOperationStatus.Success),
        NativeMethods.ERROR_COMPRESSION_NOT_BENEFICIAL => new WofOperationResult(WofOperationStatus.NotBeneficial, error),
        NativeMethods.ERROR_SHARING_VIOLATION => new WofOperationResult(WofOperationStatus.SharingViolation, error),
        NativeMethods.ERROR_ACCESS_DENIED => new WofOperationResult(WofOperationStatus.AccessDenied, error),
        NativeMethods.ERROR_NOT_SUPPORTED or NativeMethods.ERROR_INVALID_FUNCTION
            => new WofOperationResult(WofOperationStatus.NotSupported, error),
        _ => new WofOperationResult(WofOperationStatus.Failed, error),
    };

    /// <summary>Returns a human-readable message for a failing <see cref="WofOperationResult"/>.</summary>
    public static string DescribeError(WofOperationResult result) => result.Status switch
    {
        WofOperationStatus.NotBeneficial => "Already dense — compression would not save space.",
        WofOperationStatus.SharingViolation => "File is in use by another process.",
        WofOperationStatus.AccessDenied => "Access denied (try running as administrator).",
        WofOperationStatus.NotSupported => "This volume does not support transparent compression.",
        WofOperationStatus.Failed => new Win32Exception(result.ErrorCode).Message,
        _ => string.Empty,
    };
}
