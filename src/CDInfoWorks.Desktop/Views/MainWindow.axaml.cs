using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using CDInfoWorks.Desktop.Settings;
using CDInfoWorks.Desktop.ViewModels;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Metadata;

namespace CDInfoWorks.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        AvaloniaXamlLoader.Load(this);
        InitializeTrackColumns();
        InitializeLayout();
        var playback = this.FindControl<Grid>("PlaybackControls")!;
        ActualThemeVariantChanged += (_, _) => UpdatePlaybackPalette();
        UpdatePlaybackPalette();

        void UpdatePlaybackPalette() => playback.Classes.Set("playback-light", ActualThemeVariant == ThemeVariant.Light);
    }
    internal DesktopSettingsStore SettingsStore { get; } = DesktopSettingsStore.ForCurrentUser();

    private async void OpenSettings(object? sender, RoutedEventArgs e) => await ShowSettingsAsync();
    private void ExitApplication(object? sender, RoutedEventArgs e) => Close();

    internal async void ShowPlayerDriveChangeNotice(CdDrive drive)
    {
        if (!IsVisible || DataContext is not MainWindowViewModel vm ||
            !vm.AutoLookupPlayer || vm.PlayerLocation?.Invoke() is null) return;
        var close = new Button
        {
            Content = vm.Text("TagClose"), Classes = { "studio" }, IsCancel = true, IsDefault = true,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right
        };
        var dialog = new Window
        {
            Title = vm.Text("PlayerDriveNoticeTitle"), Icon = Icon, Width = 450, CanResize = false,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(18), Spacing = 12,
                Children =
                {
                    new TextBlock { Text = vm.FormatText("PlayerDriveNotice", drive.Id.Value), TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    close
                }
            }
        };
        close.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(this);
    }

    private void OpenMasterSearch(object? sender, RoutedEventArgs e)
    {
        if (this.FindControl<Button>("MasterSearchButton") is { } button) button.Flyout?.ShowAt(button);
    }

    private async void OpenEncoderSettings(object? sender, RoutedEventArgs e) => await ShowSettingsAsync("EncoderTab");
    private async void OpenSavePathSettings(object? sender, RoutedEventArgs e) => await ShowSettingsAsync("SavePathsTab");

    private void OpenDiscInformation(object? sender, EventArgs e)
    {
        this.FindControl<TextBlock>("TocCopyStatus")!.Text = "";
    }

    private async void CopyDiscToc(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { HasToc: true } vm) return;
        var feedback = this.FindControl<TextBlock>("TocCopyStatus")!;
        try
        {
            if (Clipboard is not { } clipboard) throw new InvalidOperationException();
            await clipboard.SetTextAsync(vm.TocText);
            feedback.Text = vm.Text("TocCopied");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException or UnauthorizedAccessException)
        {
            feedback.Text = vm.Text("TocCopyFailed");
        }
    }

    private async void OpenGuide(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        // The right margin keeps the text clear of the scroll bar.
        var sections = new StackPanel { Spacing = 14, Margin = new Avalonia.Thickness(0, 0, 16, 0) };
        foreach (var topic in new[] { "Disc", "Metadata", "Rip", "Tags", "Submit", "Troubleshooting" })
        {
            var bodyKey = topic == "Rip" && !vm.HasAccurateRip ? "GuideLocalRipBody" : "Guide" + topic + "Body";
            sections.Children.Add(new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = vm.Text("Guide" + topic), FontWeight = Avalonia.Media.FontWeight.SemiBold, FontSize = 16 },
                    new SelectableTextBlock { Text = vm.Text(bodyKey), TextWrapping = Avalonia.Media.TextWrapping.Wrap }
                }
            });
        }
        var close = new Button
        {
            Content = vm.Text("TagClose"), Classes = { "studio" }, IsCancel = true,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Margin = new Avalonia.Thickness(0, 12, 0, 0)
        };
        DockPanel.SetDock(close, Dock.Bottom);
        var guide = new Window
        {
            Title = vm.GuideLabel, Icon = Icon, Width = 640, Height = 600, MinWidth = 420, MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new DockPanel
            {
                Margin = new Avalonia.Thickness(20),
                Children = { close, new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = sections } }
            }
        };
        close.Click += (_, _) => guide.Close();
        await guide.ShowDialog(this);
    }

    /// <summary>Set by the app: checks GitHub for a newer release and offers to install it.</summary>
    internal Func<Task>? CheckForUpdatesAsync { get; set; }

    private async void CheckForUpdates(object? sender, RoutedEventArgs e)
    {
        if (CheckForUpdatesAsync is not { } check) return;
        var item = this.FindControl<MenuItem>("UpdateMenuItem")!;
        item.IsEnabled = false;
        try { await check(); }
        finally { item.IsEnabled = true; }
    }

    private async void OpenAbout(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var close = new Button
        {
            Content = vm.Text("TagClose"), Classes = { "studio" }, IsDefault = true, IsCancel = true,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right
        };
        var dialog = new Window
        {
            Title = vm.AboutMenuLabel, Icon = Icon, Width = 420, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(20), Spacing = 9,
                Children =
                {
                    new TextBlock { Text = vm.Heading, FontSize = 24, FontWeight = Avalonia.Media.FontWeight.SemiBold },
                    new SelectableTextBlock { Text = vm.VersionLabel },
                    new TextBlock { Text = vm.Text("AboutDescription"), TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new HyperlinkButton { Content = vm.Text("AboutPublisher"), NavigateUri = new Uri("https://cdinfo-master.com/") },
                    close
                }
            }
        };
        close.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(this);
    }

    private async void OpenTagEditor(object? sender, RoutedEventArgs e) => await ShowTagEditorAsync(loadSavedFolder: false);

    private async void OpenSavedFolderInTagEditor(object? sender, RoutedEventArgs e) => await ShowTagEditorAsync(loadSavedFolder: true);

    private async void ImportMusicCenter(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { CanImportMusicCenter: true } vm) return;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = vm.ImportMusicCenterLabel });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is { } folder && await vm.ImportMusicCenterAsync(folder))
                this.FindControl<ScrollViewer>("CandidateScrollViewer")?.ScrollToHome();
        }
        catch (Exception ex) when (TagEditorViewModel.IsFileError(ex))
        { vm.ReportMusicCenterFolderError(); }
    }

    internal Task<bool> ConfirmMusicCenterRecycleAsync(IReadOnlyList<AudioTagFileReference> files, string outputFolder)
    {
        if (DataContext is not MainWindowViewModel vm || !IsVisible || files.Count == 0)
            return Task.FromResult(false);

        var keep = new Button { Content = vm.Text("MusicCenterRecycleKeep"), IsDefault = true, IsCancel = true };
        var move = new Button { Content = vm.Text("MusicCenterRecycleMove") };
        var summary = vm.FormatText("MusicCenterRecycleQuestion", files.Count);
        var source = Path.GetDirectoryName(files[0].Path);
        var paths = string.Join(Environment.NewLine, files.Select(file => Path.GetFileName(file.Path)));
        var dialog = new Window
        {
            Title = vm.Text("MusicCenterRecycleTitle"), Width = 580, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(18), Spacing = 10,
                Children =
                {
                    new TextBlock { Text = summary, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new SelectableTextBlock
                    {
                        Text = $"{vm.Text("MusicCenterRecycleSource")}\n{source}\n\n{vm.Text("MusicCenterRecycleOutput")}\n{outputFolder}",
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap
                    },
                    new ScrollViewer
                    {
                        MaxHeight = 150, Content = new SelectableTextBlock { Text = paths, TextWrapping = Avalonia.Media.TextWrapping.Wrap }
                    },
                    new StackPanel
                    {
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                        Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { keep, move }
                    }
                }
            }
        };
        keep.Click += (_, _) => dialog.Close(false);
        move.Click += (_, _) => dialog.Close(true);
        dialog.Opened += (_, _) => keep.Focus();
        return dialog.ShowDialog<bool>(this);
    }

    private async Task ShowTagEditorAsync(bool loadSavedFolder)
    {
        if (DataContext is not MainWindowViewModel { IsIdle: true } vm) return;
        using var editor = new TagEditorViewModel(vm.Language, new());
        var window = new TagEditorWindow
        {
            DataContext = editor, SuggestedPath = vm.LastSavedFolder, AutoOpenFolder = loadSavedFolder, Main = vm
        };
        await window.ShowDialog(this);
    }

    private async void CompareSources(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { IsIdle: true } vm)
            await new DiscComparisonWindow { DataContext = vm }.ShowDialog(this);
    }

    private async void PreviewCandidate(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: CandidateViewModel candidate } || DataContext is not MainWindowViewModel vm) return;
        var dialog = new Window
        {
            Title = vm.PreviewCandidateLabel, Width = 650, Height = 510, MinWidth = 400, MinHeight = 270,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer
            {
                Content = new SelectableTextBlock { Text = candidate.Describe(System.Globalization.CultureInfo.GetCultureInfo(vm.Language)),
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Avalonia.Thickness(16) }
            }
        };
        await dialog.ShowDialog(this);
    }

    private void NextMetadataReview(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var target = vm.NextReviewCell();
        if (target?.Key.TrackNumber is int number && vm.VisibleTracks.FirstOrDefault(row => row.Number == number) is { } track &&
            this.FindControl<ListBox>("TrackList") is { } list)
        {
            list.SelectedItem = track;
            list.ScrollIntoView(track);
        }
    }

    /// <summary>The review count opens the same editor as the "next item" button, on the next undecided item.</summary>
    private void JumpToReview(object? sender, RoutedEventArgs e)
    {
        NextMetadataReview(sender, e);
        if (this.FindControl<Button>("ReviewButton") is { } button) button.Flyout?.ShowAt(button);
    }

    private async void OpenAlbumDetails(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { IsIdle: true } vm)
            await new AlbumDetailsWindow { DataContext = vm }.ShowDialog(this);
    }

    private async Task ShowSettingsAsync(string? tab = null)
    {
        if (DataContext is MainWindowViewModel { IsIdle: true } vm)
        {
            var settings = new SettingsViewModel(vm, SettingsStore);
            var window = new SettingsWindow { DataContext = settings };
            if (tab is not null) window.SelectTab(tab);
            vm.PropertyChanged += settings.UpdateAutomaticFfmpegPath;
            try { await window.ShowDialog(this); }
            finally { vm.PropertyChanged -= settings.UpdateAutomaticFfmpegPath; }
        }
    }

    private void OpenLatestQualityLog(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm) vm.OpenQualityLog(vm.LatestQualityLog);
    }

    private async void BrowseQualityLog(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = vm.BrowseQualityLogLabel,
            FileTypeFilter = [new FilePickerFileType("CD Info Works (.txt)") { Patterns = ["CDInfoWorks-*.txt", "DiscStudio-*.txt"] }]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) vm.OpenQualityLog(path);
    }

    private async void SearchCover(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { CanChooseCover: true, SelectedMetadata: { } candidate } vm) return;
        var dialog = new CoverSearchWindow { DataContext = vm.CreateCoverSearch(candidate) };
        var result = await dialog.ShowDialog<FrontCover?>(this);
        if (result is not null && ReferenceEquals(vm.SelectedMetadata, candidate)) vm.SetManualCover(result, "CoverPreviewReady");
    }

    private async void ImportCover(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { CanImportCover: true } vm) return;
        var revision = vm.CoverRevision;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = vm.CoverImportLabel,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("JPEG / PNG") { Patterns = ["*.jpg", "*.jpeg", "*.png"] }]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) await vm.ImportCoverAsync(path, revision);
    }

    private void FocusCover(object? sender, PointerPressedEventArgs e) => (sender as Control)?.Focus();

    private async void CoverKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.V || e.KeyModifiers != KeyModifiers.Control) return;
        e.Handled = true;
        await PasteCoverAsync(Clipboard);
    }

    private async void PasteCover(object? sender, RoutedEventArgs e) => await PasteCoverAsync(Clipboard);

    private async Task PasteCoverAsync(IClipboard? clipboard)
    {
        if (DataContext is not MainWindowViewModel { CanImportCover: true } vm || clipboard is null) return;
        var revision = vm.CoverRevision;
        try
        {
            using var data = await clipboard.TryGetDataAsync();
            if (data is null) { vm.ReportCoverImportError(revision); return; }
            var path = FirstImagePath(await data.TryGetFilesAsync());
            if (path is not null) { await vm.ImportCoverAsync(path, revision); return; }
            using var bitmap = await data.TryGetBitmapAsync();
            if (bitmap is null) { vm.ReportCoverImportError(revision); return; }
            vm.ImportCoverBytes(ImageBytes(bitmap), revision, "CoverClipboard");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        { vm.ReportCoverImportError(revision); }
    }

    private void CoverDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = DataContext is MainWindowViewModel { CanImportCover: true } &&
            (e.DataTransfer.Formats.Contains(DataFormat.File) || e.DataTransfer.Formats.Contains(DataFormat.Bitmap))
            ? e.DragEffects & DragDropEffects.Copy : DragDropEffects.None;
        (sender as Border)?.Classes.Set("drag", e.DragEffects == DragDropEffects.Copy);
        e.Handled = true;
    }

    private void CoverDragLeave(object? sender, RoutedEventArgs e) => (sender as Border)?.Classes.Remove("drag");

    private async void CoverDrop(object? sender, DragEventArgs e)
    {
        (sender as Border)?.Classes.Remove("drag");
        e.Handled = true;
        if (DataContext is not MainWindowViewModel { CanImportCover: true } vm) return;
        var revision = vm.CoverRevision;
        try
        {
            var path = FirstImagePath(e.DataTransfer.TryGetFiles());
            if (path is not null) { await vm.ImportCoverAsync(path, revision); return; }
            using var bitmap = e.DataTransfer.TryGetBitmap();
            if (bitmap is null) { vm.ReportCoverImportError(revision); return; }
            vm.ImportCoverBytes(ImageBytes(bitmap), revision, "CoverLocal");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        { vm.ReportCoverImportError(revision); }
    }

    private static string? FirstImagePath(IStorageItem[]? files) => files?
        .OfType<IStorageFile>()
        .Select(file => file.TryGetLocalPath())
        .FirstOrDefault(path => Path.GetExtension(path)?.ToLowerInvariant() is ".jpg" or ".jpeg" or ".png");

    private static byte[] ImageBytes(Bitmap bitmap)
    {
        if ((long)bitmap.PixelSize.Width * bitmap.PixelSize.Height > 20_000_000)
            throw new InvalidDataException("Clipboard image dimensions are too large.");
        using var output = new MemoryStream();
        bitmap.Save(output, PngBitmapEncoderOptions.Default);
        return output.ToArray();
    }

    private void ResetCover(object? sender, RoutedEventArgs e) => (DataContext as MainWindowViewModel)?.ResetCover();
}
