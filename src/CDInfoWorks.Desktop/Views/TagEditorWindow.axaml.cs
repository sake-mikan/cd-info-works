using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using CDInfoWorks.Desktop.ViewModels;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Metadata;

namespace CDInfoWorks.Desktop.Views;

public sealed partial class TagEditorWindow : Window
{
    public TagEditorWindow() => AvaloniaXamlLoader.Load(this);
    internal string SuggestedPath { get; set; } = "";
    internal bool AutoOpenFolder { get; init; }
    internal MainWindowViewModel? Main { get; init; }
    private bool askingDiscard;
    private TagEditorViewModel? selectionModel;
    private bool synchronizingRows;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (selectionModel is not null) selectionModel.PropertyChanged -= SyncTrackRows;
        selectionModel = DataContext as TagEditorViewModel;
        if (selectionModel is not null) selectionModel.PropertyChanged += SyncTrackRows;
        RefreshTrackRows();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (selectionModel is not null) selectionModel.PropertyChanged -= SyncTrackRows;
        base.OnClosed(e);
    }

    private void SyncTrackRows(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TagEditorViewModel.VisibleFiles) or nameof(TagEditorViewModel.SelectionText))
            RefreshTrackRows();
    }

    private void RefreshTrackRows()
    {
        if (synchronizingRows || this.FindControl<ListBox>("TagFiles") is not { } list) return;
        synchronizingRows = true;
        try
        {
            var files = selectionModel?.VisibleFiles;
            if (!ReferenceEquals(list.ItemsSource, files)) list.ItemsSource = files;
            var indices = files?.Select((file, index) => (file, index)).Where(row => row.file.Checked).Select(row => row.index).ToArray() ?? [];
            if (list.Selection.SelectedIndexes.SequenceEqual(indices)) return;
            list.Selection.BeginBatchUpdate();
            try
            {
                list.Selection.Clear();
                foreach (var index in indices) list.Selection.Select(index);
            }
            finally { list.Selection.EndBatchUpdate(); }
        }
        finally { synchronizingRows = false; }
    }

    private void TrackSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!synchronizingRows && sender is ListBox list && selectionModel is { } vm)
        {
            synchronizingRows = true;
            try { vm.SetSelection(list.SelectedItems?.OfType<TagEditorFile>().ToArray() ?? []); }
            finally { synchronizingRows = false; }
        }
    }

    private void EditTagCell(object? sender, TappedEventArgs e)
    {
        if (sender is not TextBlock { DataContext: TagEditorFile file, Tag: string tag } cell ||
            selectionModel is not { CanChangeSelection: true } vm || !Enum.TryParse<AudioTagField>(tag, out var field)) return;

        e.Handled = true;
        var multiline = AudioTagEditor.IsMultivalued(field);
        var label = vm.Text("TagField" + field);
        var input = new TextBox { Text = string.Join(Environment.NewLine, file.TagValues(field)), AcceptsReturn = multiline };
        AutomationProperties.SetName(input, label);
        var apply = new Button { Content = vm.Text("TagApplyCell"), Classes = { "rip" } };
        var cancel = new Button { Content = vm.Text("CancelLabel"), Classes = { "studio" } };
        var flyout = new Flyout
        {
            Placement = PlacementMode.Bottom,
            Content = new StackPanel
            {
                Width = 320, Spacing = 7,
                Children =
                {
                    new TextBlock { Text = label },
                    input,
                    new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6, Children = { apply, cancel } }
                }
            }
        };
        void Apply()
        {
            vm.StageCell(file, field, input.Text ?? "");
            flyout.Hide();
        }
        apply.Click += (_, _) => Apply();
        cancel.Click += (_, _) => flyout.Hide();
        input.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter && (!multiline || args.KeyModifiers.HasFlag(KeyModifiers.Control)))
            {
                args.Handled = true;
                Apply();
            }
            else if (args.Key == Key.Escape)
            {
                args.Handled = true;
                flyout.Hide();
            }
        };
        flyout.Opened += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };
        flyout.ShowAt(cell);
    }

    private void SortFiles(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out var column) && DataContext is TagEditorViewModel vm)
            vm.SortFiles(column);
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (AutoOpenFolder && DataContext is TagEditorViewModel editor)
        {
            await editor.OpenFolderAsync(SuggestedPath);
            editor.CheckVisibleCommand.Execute(null);
        }
    }

    private async void LoadCandidates(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TagEditorViewModel editor || Main is null) return;
        var map = await editor.LoadDiscContextAsync();
        if (map is null || !IsVisible) return;
        var review = Main.ReviewSavedDisc(map.Toc);
        var dialog = new DiscComparisonWindow { DataContext = review, ForTagEditor = true };
        if (await dialog.ShowDialog<bool>(this))
            editor.StageCandidateTags(map, review.ReviewedTags());
    }

    private async void CopyMusicCenterTags(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TagEditorViewModel { CanFindCandidates: true } editor) return;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = editor.Text("MusicCenterFolder") });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is { } folder && await editor.StageMusicCenterTagsAsync(folder) && IsVisible)
                await ShowChangesAsync(editor);
        }
        catch (Exception ex) when (TagEditorViewModel.IsFileError(ex)) { editor.Status = editor.Text("TagTransferFailed"); }
    }

    private async void ShowChanges(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TagEditorViewModel editor) await ShowChangesAsync(editor);
    }

    private async Task ShowChangesAsync(TagEditorViewModel editor)
    {
        var dialog = new Window
        {
            Title = editor.ChangesLabel, Width = 680, Height = 470, MinWidth = 410, MinHeight = 280,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer
            {
                Content = new SelectableTextBlock
                {
                    Text = editor.PreviewChanges(), Margin = new Avalonia.Thickness(14), TextWrapping = Avalonia.Media.TextWrapping.Wrap
                }
            }
        };
        await dialog.ShowDialog(this);
    }

    private async void BrowseFiles(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TagEditorViewModel vm) return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new()
            {
                Title = vm.OpenFilesLabel,
                SuggestedStartLocation = await SuggestedFolderAsync(),
                AllowMultiple = true,
                FileTypeFilter = [new("MP3 / FLAC / M4A / MP4 / WAV / WMA") { Patterns = AudioTagEditor.Extensions.Select(ext => "*" + ext).ToArray() }]
            });
            await vm.OpenAsync(files.Select(file => file.TryGetLocalPath()).OfType<string>());
        }
        catch (Exception ex) when (TagEditorViewModel.IsFileError(ex)) { vm.Status = vm.Text("TagFileError"); }
    }

    private async void BrowseFolder(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TagEditorViewModel vm) return;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new()
            {
                Title = vm.OpenFolderLabel,
                SuggestedStartLocation = await SuggestedFolderAsync()
            });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path)
            {
                SuggestedPath = path;
                await vm.OpenFolderAsync(path);
            }
        }
        catch (Exception ex) when (TagEditorViewModel.IsFileError(ex)) { vm.Status = vm.Text("TagFileError"); }
    }

    private async ValueTask<IStorageFolder?> SuggestedFolderAsync() => Directory.Exists(SuggestedPath)
        ? await StorageProvider.TryGetFolderFromPathAsync(SuggestedPath) : null;

    private async void BrowseCover(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TagEditorViewModel vm) return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new()
            {
                Title = vm.ReplaceCoverLabel,
                FileTypeFilter = [new("JPEG / PNG") { Patterns = ["*.jpg", "*.jpeg", "*.png"] }]
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            await using var input = System.IO.File.OpenRead(path);
            if (input.Length > FrontCover.MaximumBytes) throw new InvalidDataException("Cover image is too large.");
            var bytes = new byte[input.Length];
            await input.ReadExactlyAsync(bytes);
            vm.SetCover(bytes);
        }
        catch (Exception ex) when (TagEditorViewModel.IsFileError(ex)) { vm.Status = vm.Text("TagCoverError"); }
    }

    private void CloseEditor(object? sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (DataContext is TagEditorViewModel vm && (vm.Dirty || vm.Busy))
        {
            vm.PreventClose();
            e.Cancel = true;
            if (!vm.Busy && !askingDiscard && e.CloseReason == WindowCloseReason.WindowClosing) _ = ConfirmDiscardAsync(vm);
        }
        base.OnClosing(e);
    }

    private async Task ConfirmDiscardAsync(TagEditorViewModel vm)
    {
        askingDiscard = true;
        var discard = new Button { Content = vm.DiscardLabel };
        var keep = new Button { Content = vm.Text("TagKeepEditing"), IsDefault = true, IsCancel = true };
        var dialog = new Window
        {
            Title = vm.Title, Width = 460, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(16), Spacing = 12,
                Children =
                {
                    new TextBlock { Text = vm.Text("TagUnsaved"), TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { keep, discard } }
                }
            }
        };
        keep.Click += (_, _) => dialog.Close(false);
        discard.Click += (_, _) => dialog.Close(true);
        try
        {
            if (await dialog.ShowDialog<bool>(this))
            {
                vm.DiscardCommand.Execute(null);
                Close();
            }
        }
        finally { askingDiscard = false; }
    }
}
