using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using CDInfoWorks.Desktop.ViewModels;
using CDInfoWorks.Desktop.Settings;

namespace CDInfoWorks.Desktop.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow() => AvaloniaXamlLoader.Load(this);
    private int? priorityDrag;
    internal void SelectEncoderTab() =>
        this.FindControl<TabControl>("SettingsTabs")!.SelectedItem = this.FindControl<TabItem>("EncoderTab");

    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is SettingsViewModel settings) settings.UseAutoEncoderCommand.Cancel();
        base.OnClosed(e);
    }

    private void InsertAlbumToken(object? sender, RoutedEventArgs e) =>
        InsertToken(sender, this.FindControl<TextBox>("AlbumTemplateBox"));

    private void InsertTrackToken(object? sender, RoutedEventArgs e) =>
        InsertToken(sender, this.FindControl<TextBox>("TrackTemplateBox"));

    private static void InsertToken(object? sender, TextBox? box)
    {
        if (box is null || sender is not Button { Content: string token }) return;
        var text = box.Text ?? "";
        var start = Math.Clamp(Math.Min(box.SelectionStart, box.SelectionEnd), 0, text.Length);
        var end = Math.Clamp(Math.Max(box.SelectionStart, box.SelectionEnd), start, text.Length);
        box.SetCurrentValue(TextBox.TextProperty, text[..start] + token + text[end..]);
        box.Focus();
        box.CaretIndex = start + token.Length;
        box.SelectionStart = box.SelectionEnd = box.CaretIndex;
    }

    private async void BrowseFfmpeg(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel settings && await PickEncoderAsync(settings, ["ffmpeg.exe"]) is { } path)
            settings.FfmpegPath = path;
    }

    private async void BrowseLame(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel settings && await PickEncoderAsync(settings, ["lame.exe", "lame_enc.dll"]) is { } path)
            settings.LamePath = path;
    }

    private async Task<string?> PickEncoderAsync(SettingsViewModel settings, IReadOnlyList<string> patterns)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = settings.BrowseEncoderLabel,
            FileTypeFilter = [new FilePickerFileType(settings.EncoderLabel) { Patterns = patterns }]
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private void Save(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel settings && settings.TrySave()) Close();
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();

    private async void ResetSettings(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel settings) return;
        var main = settings.Main;
        if (!await ShowSettingsPromptAsync(settings.ResetSettingsLabel, main.Text("ResetSettingsConfirm"),
            settings.CancelLabel, settings.ResetSettingsLabel)) return;

        var installer = main.EncoderSetup;
        var paths = installer?.FindLocalAppDataExecutables() ?? [];
        var remove = paths.Count > 0 && await ShowSettingsPromptAsync(main.Text("ResetFfmpegTitle"),
            main.Text("ResetFfmpegConfirm") + "\n\n" + string.Join("\n", paths),
            main.Text("ResetFfmpegKeep"), main.Text("ResetFfmpegDelete"));

        if (!settings.TryReset()) return;
        settings.UseAutoEncoderCommand.Cancel();
        if (remove && installer is not null)
        {
            IsEnabled = false;
            bool removed;
            try { removed = await installer.RemoveLocalAppDataExecutablesAsync(paths); }
            finally { IsEnabled = true; }
            main.ShowEncoderSetupStatus(null);
            if (!removed && IsVisible)
                await ShowSettingsPromptAsync(main.Text("ResetFfmpegTitle"), main.Text("ResetFfmpegFailed"), main.Text("TagClose"));
        }
        if (IsVisible) Close();
    }

    private Task<bool> ShowSettingsPromptAsync(string title, string message, string dismiss, string? accept = null)
    {
        var cancel = new Button { Content = dismiss, Classes = { "studio" }, IsDefault = true, IsCancel = true };
        var actions = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancel }
        };
        var dialog = new Window
        {
            Title = title, Icon = Icon, Width = 470, CanResize = false, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Spacing = 16, Margin = new Avalonia.Thickness(18),
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    actions
                }
            }
        };
        cancel.Click += (_, _) => dialog.Close(false);
        if (accept is not null)
        {
            var confirm = new Button { Content = accept, Classes = { "studio" } };
            confirm.Click += (_, _) => dialog.Close(true);
            actions.Children.Add(confirm);
        }
        return dialog.ShowDialog<bool>(this);
    }

    private void UseAlbumPreset(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string template } && DataContext is SettingsViewModel settings) settings.AlbumTemplate = template;
    }

    private async void StartPriorityDrag(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: SourcePriorityRow row } control || !e.GetCurrentPoint(control).Properties.IsLeftButtonPressed) return;
        priorityDrag = row.Position;
        try
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.CreateText(row.Display));
            await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move);
        }
        finally { priorityDrag = null; }
    }

    private void PriorityDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = priorityDrag is not null ? e.DragEffects & DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void PriorityDrop(object? sender, DragEventArgs e)
    {
        if (priorityDrag is int from && sender is Control { DataContext: SourcePriorityRow row } && DataContext is SettingsViewModel settings)
        {
            settings.MovePriority(from, row.Position);
            e.Handled = true;
        }
    }

    private async void ManageChoices(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel { Main: { ChoicesStore: { } store } main } settings) return;
        var list = new ListBox();
        var feedback = new TextBlock();
        var delete = new Button { Content = main.Text("DeleteChoice"), IsEnabled = false };
        var close = new Button { Content = main.Text("TagClose") };
        var actions = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { delete, close } };
        var layout = new Grid { RowDefinitions = new("*,Auto,Auto"), RowSpacing = 8, Margin = new Avalonia.Thickness(12) };
        Grid.SetRow(feedback, 1);
        Grid.SetRow(actions, 2);
        layout.Children.Add(list);
        layout.Children.Add(feedback);
        layout.Children.Add(actions);
        var dialog = new Window { Title = settings.ManageChoicesLabel, Width = 620, Height = 390, MinWidth = 440, MinHeight = 280,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = layout };
        void Refresh()
        {
            try
            {
                var entries = store.Entries();
                list.ItemsSource = entries;
                if (entries.Count == 0) feedback.Text = main.Text("NoSavedChoices");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { feedback.Text = main.Text("ChoicesSaveFailed"); }
        }
        list.SelectionChanged += (_, _) => delete.IsEnabled = list.SelectedItem is SavedChoiceEntry;
        delete.Click += (_, _) =>
        {
            if (list.SelectedItem is not SavedChoiceEntry entry) return;
            try
            {
                main.DeleteSavedChoices(entry.DiscId);
                Refresh();
                feedback.Text = main.Text("ChoiceDeleted");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { feedback.Text = main.Text("ChoicesSaveFailed"); }
        };
        close.Click += (_, _) => dialog.Close();
        Refresh();
        await dialog.ShowDialog(this);
    }

    private async void BrowseOutputDirectory(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel settings) return;
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = settings.OutputDirectoryLabel, AllowMultiple = false
        });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } directory) settings.OutputDirectory = directory;
    }
}
