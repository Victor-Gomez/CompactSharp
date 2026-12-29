using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace CompactSharp.Services;

public enum RelaunchResult
{
    Started,
    Cancelled,
    Failed,
}

/// <summary>Helpers for detecting and (on demand) requesting administrator elevation.</summary>
public static class Elevation
{
    /// <summary>True if the current process is running elevated (as an administrator).</summary>
    public static bool IsElevated { get; } = DetectElevated();

    private static bool DetectElevated()
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Relaunches this app elevated (triggering the UAC prompt), passing <paramref name="folder"/>
    /// so it re-opens on the same folder.
    /// </summary>
    public static RelaunchResult RelaunchAsAdministrator(string? folder, out string? error)
    {
        error = null;
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            error = "Could not determine the application path.";
            return RelaunchResult.Failed;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = true, // required for the "runas" verb / UAC prompt
            Verb = "runas",
        };

        if (!string.IsNullOrEmpty(folder))
        {
            startInfo.Arguments = $"\"{folder}\"";
        }

        try
        {
            Process.Start(startInfo);
            return RelaunchResult.Started;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED
        {
            return RelaunchResult.Cancelled;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return RelaunchResult.Failed;
        }
    }
}
