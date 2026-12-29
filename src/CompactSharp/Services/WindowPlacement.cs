using System.Runtime.InteropServices;

namespace CompactSharp.Services;

/// <summary>
/// Persists and restores a window's placement via Win32 <c>GetWindowPlacement</c>/
/// <c>SetWindowPlacement</c>. Unlike raw move/resize this correctly round-trips the
/// <em>maximized</em> state and keeps the normal (restored) rectangle, so a window that was
/// closed maximized re-opens maximized — and un-maximizes back to its previous size.
/// </summary>
public static partial class WindowPlacement
{
    private const uint SW_SHOWNORMAL = 1;
    private const uint SW_SHOWMINIMIZED = 2;
    private const uint SW_SHOWMAXIMIZED = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public uint length;
        public uint flags;
        public uint showCmd;
        public POINT ptMinPosition;
        public POINT ptMaxPosition;
        public RECT rcNormalPosition;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowPlacement(nint hWnd, ref WINDOWPLACEMENT lpwndpl);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPlacement(nint hWnd, ref WINDOWPLACEMENT lpwndpl);

    /// <summary>The normal (restored) rectangle and whether the window is maximized.</summary>
    public readonly record struct Placement(int Left, int Top, int Width, int Height, bool Maximized);

    /// <summary>Reads the current placement, or null on failure.</summary>
    public static Placement? Get(nint hwnd)
    {
        var wp = new WINDOWPLACEMENT { length = (uint)Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(hwnd, ref wp))
        {
            return null;
        }

        RECT r = wp.rcNormalPosition;
        // Minimized isn't a state we want to persist — treat it as normal.
        bool maximized = wp.showCmd == SW_SHOWMAXIMIZED;
        return new Placement(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, maximized);
    }

    /// <summary>Applies a previously saved placement.</summary>
    public static void Set(nint hwnd, Placement p)
    {
        var wp = new WINDOWPLACEMENT
        {
            length = (uint)Marshal.SizeOf<WINDOWPLACEMENT>(),
            flags = 0,
            showCmd = p.Maximized ? SW_SHOWMAXIMIZED : SW_SHOWNORMAL,
            rcNormalPosition = new RECT
            {
                Left = p.Left,
                Top = p.Top,
                Right = p.Left + p.Width,
                Bottom = p.Top + p.Height,
            },
        };
        SetWindowPlacement(hwnd, ref wp);
    }
}
