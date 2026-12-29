using System.Runtime.InteropServices;

namespace CompactSharp.Services;

/// <summary>Drives the Windows taskbar button's progress indicator via ITaskbarList3.</summary>
public static class TaskbarProgress
{
    public enum State
    {
        None = 0,
        Indeterminate = 0x1,
        Normal = 0x2,
        Error = 0x4,
        Paused = 0x8,
    }

    private static ITaskbarList3? _taskbar;
    private static bool _failed;

    private static ITaskbarList3? Instance()
    {
        if (_taskbar is not null || _failed)
        {
            return _taskbar;
        }

        try
        {
            Type? type = Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"));
            _taskbar = (ITaskbarList3?)(type is null ? null : Activator.CreateInstance(type));
            _taskbar?.HrInit();
        }
        catch
        {
            _failed = true;
            _taskbar = null;
        }

        return _taskbar;
    }

    /// <summary>Sets a determinate progress value (0..100) on the given window's taskbar button.</summary>
    public static void SetValue(nint hwnd, double percent)
    {
        try
        {
            ITaskbarList3? tb = Instance();
            if (tb is null || hwnd == 0)
            {
                return;
            }

            tb.SetProgressState(hwnd, State.Normal);
            tb.SetProgressValue(hwnd, (ulong)Math.Clamp(percent, 0, 100), 100);
        }
        catch
        {
            // Ignore — non-critical cosmetic feature.
        }
    }

    public static void SetState(nint hwnd, State state)
    {
        try
        {
            if (hwnd != 0)
            {
                Instance()?.SetProgressState(hwnd, state);
            }
        }
        catch
        {
            // Ignore.
        }
    }

    /// <summary>Clears the taskbar progress indicator.</summary>
    public static void Clear(nint hwnd) => SetState(hwnd, State.None);

    [ComImport]
    [Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        // ITaskbarList
        void HrInit();
        void AddTab(nint hwnd);
        void DeleteTab(nint hwnd);
        void ActivateTab(nint hwnd);
        void SetActiveAlt(nint hwnd);

        // ITaskbarList2
        void MarkFullscreenWindow(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);

        // ITaskbarList3 (only the members we use are declared past this point)
        void SetProgressValue(nint hwnd, ulong completed, ulong total);
        void SetProgressState(nint hwnd, State state);
    }
}
