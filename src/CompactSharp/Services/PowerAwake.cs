using System.Runtime.InteropServices;

namespace CompactSharp.Services;

/// <summary>Keeps the machine awake for the duration of a long operation.</summary>
public static partial class PowerAwake
{
    [Flags]
    private enum ExecutionState : uint
    {
        Continuous = 0x80000000,
        SystemRequired = 0x00000001,
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint SetThreadExecutionState(ExecutionState esFlags);

    /// <summary>Prevents the system from sleeping (display may still turn off). Call once per op start.</summary>
    public static void Prevent() =>
        SetThreadExecutionState(ExecutionState.Continuous | ExecutionState.SystemRequired);

    /// <summary>Restores normal power behaviour. Call when the op ends.</summary>
    public static void Restore() => SetThreadExecutionState(ExecutionState.Continuous);
}
