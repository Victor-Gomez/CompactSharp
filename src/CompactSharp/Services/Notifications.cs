using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace CompactSharp.Services;

/// <summary>Thin wrapper over Windows App SDK toast notifications (best-effort, unpackaged-safe).</summary>
public static class Notifications
{
    private static bool _registered;

    public static void Register()
    {
        try
        {
            AppNotificationManager.Default.Register();
            _registered = true;
        }
        catch
        {
            _registered = false;
        }
    }

    public static void Unregister()
    {
        try
        {
            if (_registered)
            {
                AppNotificationManager.Default.Unregister();
            }
        }
        catch
        {
            // Ignore.
        }
    }

    /// <summary>Shows a simple two-line toast. No-op if registration failed.</summary>
    public static void Show(string title, string message)
    {
        if (!_registered)
        {
            return;
        }

        try
        {
            AppNotification notification = new AppNotificationBuilder()
                .AddText(title)
                .AddText(message)
                .BuildNotification();
            AppNotificationManager.Default.Show(notification);
        }
        catch
        {
            // Ignore — notifications are non-essential.
        }
    }
}
