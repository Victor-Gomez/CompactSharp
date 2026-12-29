using CompactSharp.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace CompactSharp.Views;

/// <summary>Hosts the entire app UI. Lives inside <see cref="MainWindow"/> so that compiled
/// x:Bind converters resolve against a FrameworkElement root.</summary>
public sealed partial class MainView : UserControl
{
    public MainView()
    {
        InitializeComponent();
        // Apply the persisted theme to the whole UI tree.
        RequestedTheme = ViewModel.ThemeMode;
    }

    public MainViewModel ViewModel { get; } = new();

    /// <summary>The element the window uses as its draggable title bar.</summary>
    public UIElement TitleBar => AppTitleBar;

    /// <summary>Matches the title bar to the system caption buttons: reserves their width on the
    /// right so content doesn't sit under them, and sizes the bar (and the stretched theme button)
    /// to their exact height so the theme button lines up with minimize / maximize / close.</summary>
    public void SetCaptionMetrics(double rightInsetEffectivePx, double heightEffectivePx)
    {
        AppTitleBar.Padding = new Thickness(16, 0, Math.Max(0, rightInsetEffectivePx), 0);
        if (heightEffectivePx > 0)
        {
            AppTitleBar.Height = heightEffectivePx;
        }
    }

    private void OnThemeToggleClick(object sender, RoutedEventArgs e)
    {
        ViewModel.CycleTheme();
        RequestedTheme = ViewModel.ThemeMode;
    }

    private async void OnBrowseSplitClick(SplitButton sender, SplitButtonClickEventArgs args) => await BrowseAsync();

    private async Task BrowseAsync()
    {
        if (App.MainWindow is null)
        {
            return;
        }

        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        string? path = Services.NativeFolderPicker.Pick(hwnd, "Select a folder to compress");
        if (!string.IsNullOrEmpty(path))
        {
            await ViewModel.LoadFolderAsync(path);
        }
    }

    private void OnRecentFlyoutOpening(object? sender, object e)
    {
        RecentFlyout.Items.Clear();
        if (ViewModel.RecentFolders.Count == 0)
        {
            RecentFlyout.Items.Add(new MenuFlyoutItem { Text = "No recent folders", IsEnabled = false });
            return;
        }

        foreach (string folder in ViewModel.RecentFolders)
        {
            string path = folder;
            var item = new MenuFlyoutItem
            {
                Text = System.IO.Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } name ? name : path,
            };
            ToolTipService.SetToolTip(item, path);
            item.Click += async (_, _) =>
            {
                if (System.IO.Directory.Exists(path))
                {
                    await ViewModel.LoadFolderAsync(path);
                }
            };
            RecentFlyout.Items.Add(item);
        }
    }

    private void OnOpenInExplorerClick(object sender, RoutedEventArgs e)
    {
        string? folder = ViewModel.SelectedFolder;
        if (!string.IsNullOrEmpty(folder) && System.IO.Directory.Exists(folder))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = folder,
                UseShellExecute = true,
            });
        }
    }

    private async void OnEditExcludeClick(object sender, RoutedEventArgs e)
    {
        var editor = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            Height = 320,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
            Text = string.Join(Environment.NewLine, ViewModel.ExcludePatterns),
        };
        ScrollViewer.SetVerticalScrollBarVisibility(editor, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(editor, ScrollBarVisibility.Auto);

        var dialog = new ContentDialog
        {
            Title = "Exclude patterns",
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock
                    {
                        Text = "One gitignore-style glob pattern per line. Lines with a path separator " +
                               "(e.g. *:\\Windows*) exclude locations; others (e.g. *.jpg, *.m[24]v) mark " +
                               "already-compressed files. Supports *, ?, [abc] and {a,b,c}.",
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 12,
                        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                    },
                    editor,
                },
            },
            PrimaryButtonText = "Save",
            SecondaryButtonText = "Reset to defaults",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };

        ContentDialogResult result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            ViewModel.UpdateExcludePatterns(editor.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        }
        else if (result == ContentDialogResult.Secondary)
        {
            ViewModel.UpdateExcludePatterns(CompactSharp.Core.Analysis.SkipRules.DefaultPatterns);
            // Re-open so the user sees the restored defaults.
            OnEditExcludeClick(sender, e);
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Analyze folder";
            e.DragUIOverride.IsCaptionVisible = true;
            e.DragUIOverride.IsGlyphVisible = true;
            DropVeil.Visibility = Visibility.Visible;
        }
        else
        {
            e.AcceptedOperation = DataPackageOperation.None;
        }
    }

    private void OnDragLeave(object sender, DragEventArgs e) => DropVeil.Visibility = Visibility.Collapsed;

    private async void OnRestartAsAdminClick(object sender, RoutedEventArgs e)
    {
        // Relaunch elevated on the current folder; if the UAC prompt is accepted, close this instance.
        Services.RelaunchResult result = Services.Elevation.RelaunchAsAdministrator(ViewModel.SelectedFolder, out string? error);
        switch (result)
        {
            case Services.RelaunchResult.Started:
                App.MainWindow?.Close();
                break;
            case Services.RelaunchResult.Failed:
                await new ContentDialog
                {
                    Title = "Couldn't restart as administrator",
                    Content = error ?? "The elevation request failed.",
                    CloseButtonText = "OK",
                    XamlRoot = XamlRoot,
                }.ShowAsync();
                break;
            // Cancelled: user declined the UAC prompt — do nothing.
        }
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        DropVeil.Visibility = Visibility.Collapsed;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        DragOperationDeferral deferral = e.GetDeferral();
        try
        {
            IReadOnlyList<IStorageItem> items = await e.DataView.GetStorageItemsAsync();
            if (items.FirstOrDefault(i => i is StorageFolder) is StorageFolder storageFolder)
            {
                await ViewModel.LoadFolderAsync(storageFolder.Path);
            }
            else if (items.FirstOrDefault() is { } file && !string.IsNullOrEmpty(file.Path))
            {
                string? dir = System.IO.Path.GetDirectoryName(file.Path);
                if (!string.IsNullOrEmpty(dir))
                {
                    await ViewModel.LoadFolderAsync(dir);
                }
            }
        }
        finally
        {
            deferral.Complete();
        }
    }
}
