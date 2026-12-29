using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;

namespace CompactSharp;

/// <summary>Application entry point. Creates and activates the single main window.</summary>
public partial class App : Application
{
    [ModuleInitializer]
    internal static void InitWindowsAppRuntimeBaseDirectory()
    {
        // Required when PublishSingleFile=true so the Windows App SDK bootstrapper
        // resolves native/content assets from the extracted base directory.
        Environment.SetEnvironmentVariable("MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY", AppContext.BaseDirectory);
    }

    private Window? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
        Services.Notifications.Register();
    }

    public static Window? MainWindow { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            var window = new MainWindow();
            _window = window;
            MainWindow = window;
            window.Activate();

            // Open a folder passed on the command line (e.g. Explorer "Send to" or CLI usage),
            // otherwise restore the folder from the previous session.
            string[] cmd = Environment.GetCommandLineArgs();
            string? folder = cmd.Skip(1).FirstOrDefault(System.IO.Directory.Exists);
            if (folder is null && window.ViewModel.LastFolder is { } last && System.IO.Directory.Exists(last))
            {
                folder = last;
            }

            if (folder is not null)
            {
                window.DispatcherQueue.TryEnqueue(async () =>
                    await window.ViewModel.LoadFolderAsync(folder, autoAnalyze: false));
            }
        }
        catch (Exception ex)
        {
            try
            {
                System.IO.File.WriteAllText(
                    System.IO.Path.Combine(System.IO.Path.GetTempPath(), "compactsharp_startup_error.txt"),
                    ex.ToString());
            }
            catch { /* ignore */ }

            throw;
        }
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        System.Diagnostics.Debug.WriteLine($"Unhandled exception: {e.Exception}");
        try
        {
            System.IO.File.WriteAllText(
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "compactsharp_startup_error.txt"),
                e.Message + "\n\n" + e.Exception);
        }
        catch { /* ignore */ }

        e.Handled = true;
    }
}
