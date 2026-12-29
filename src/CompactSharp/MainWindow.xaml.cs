using System.ComponentModel;
using CompactSharp.Services;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace CompactSharp;

/// <summary>The single application window. Owns the title bar and backdrop; UI lives in MainView.</summary>
public sealed partial class MainWindow : Window
{
    private nint _hwnd;

    /// <summary>The main view model, for command-line / activation-driven folder loading.</summary>
    public ViewModels.MainViewModel ViewModel => Root.ViewModel;

    public MainWindow()
    {
        InitializeComponent();

        Title = "CompactSharp";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(Root.TitleBar);

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);

        if (AppWindow?.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 720;
            presenter.PreferredMinimumHeight = 560;
        }

        RestoreBounds();

        if (AppWindow is not null)
        {
            AppWindow.SetIcon("Assets\\app.ico");
        }

        // Mirror the view model's progress onto the taskbar button.
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        Closed += OnClosed;

        // Keep title-bar content clear of the system caption buttons (min/max/close),
        // re-measuring on DPI / caption-size changes.
        Root.Loaded += (_, _) => UpdateCaptionInset();
        if (AppWindow is not null)
        {
            AppWindow.Changed += (_, args) =>
            {
                if (args.DidSizeChange)
                {
                    UpdateCaptionInset();
                }
            };
        }
    }

    private void UpdateCaptionInset()
    {
        if (AppWindow?.TitleBar is { } titleBar)
        {
            double scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
            if (scale <= 0)
            {
                scale = 1.0;
            }

            Root.SetCaptionMetrics(titleBar.RightInset / scale, titleBar.Height / scale);
        }
    }

    private void RestoreBounds()
    {
        if (AppWindow is null)
        {
            return;
        }

        if (ViewModel.SavedPlacement is { } placement)
        {
            // SetWindowPlacement restores size, position and the maximized state together,
            // and clamps an off-screen rectangle back onto a visible monitor for us.
            WindowPlacement.Set(_hwnd, placement);
        }
        else
        {
            AppWindow.Resize(new SizeInt32(1040, 880));
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ViewModel.ShowProgress) or nameof(ViewModel.ProgressValue)
            or nameof(ViewModel.IsIndeterminate))
        {
            if (ViewModel.ShowProgress)
            {
                if (ViewModel.IsIndeterminate)
                {
                    TaskbarProgress.SetState(_hwnd, TaskbarProgress.State.Indeterminate);
                }
                else
                {
                    TaskbarProgress.SetValue(_hwnd, ViewModel.ProgressValue);
                }
            }
            else
            {
                TaskbarProgress.Clear(_hwnd);
            }
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        ViewModel.Shutdown();
        TaskbarProgress.Clear(_hwnd);
        Notifications.Unregister();

        // Persist size, position and maximized state together.
        if (WindowPlacement.Get(_hwnd) is { } placement)
        {
            ViewModel.SaveWindowPlacement(placement);
        }
    }
}
