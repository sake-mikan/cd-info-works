using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using CDInfoWorks.Desktop.ViewModels;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Metadata;

namespace CDInfoWorks.Desktop.Views;

public partial class MainWindow
{
    internal FreedbJapaneseSubmitter? FreedbSubmitter { get; set; }

    private async void SubmitToFreedb(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || FreedbSubmitter is not { } submitter) return;
        if (vm.SubmissionToc is not { } toc || !FreedbJapaneseSubmitter.CanSubmit(toc))
        {
            await UpdateDialog.ShowMessageAsync(this, vm, vm.Text("FreedbSubmitUnsupported"), vm.Text("FreedbSubmitTitle"));
            return;
        }
        await ShowFreedbSubmitDialogAsync(vm, submitter, toc, vm.SubmissionValues());
    }

    private async Task ShowFreedbSubmitDialogAsync(MainWindowViewModel vm, FreedbJapaneseSubmitter submitter, DiscToc toc,
        IReadOnlyDictionary<FieldKey, string> values)
    {
        var discId = DiscIdentifiers.Freedb(toc);
        var category = new ComboBox { ItemsSource = FreedbJapaneseSubmitter.Categories, SelectedItem = "misc", MinWidth = 160 };
        var email = new TextBox { Text = vm.FreedbSubmitEmail ?? "", MinWidth = 300, MaxLength = 254, PlaceholderText = "name@example.com" };
        var status = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap };
        var preview = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Height = 300,
            FontFamily = new FontFamily("Consolas, monospace")
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(preview, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        // A scroll bar that overlays the text hides the last line; keep it beside the text instead.
        ScrollViewer.SetAllowAutoHide(preview, false);
        var test = new Button { Content = vm.Text("FreedbSubmitTest") };
        var send = new Button { Content = vm.Text("FreedbSubmitSend"), Classes = { "studio" } };
        var close = new Button { Content = vm.Text("TagClose"), IsCancel = true };
        var notes = new StackPanel { Spacing = 8 };
        notes.Children.Add(new TextBlock { Text = vm.Text("FreedbSubmitIntro"), TextWrapping = TextWrapping.Wrap });
        notes.Children.Add(new TextBlock
        {
            Text = vm.Text("FreedbSubmitWarning"), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold
        });
        if (vm.PendingCount > 0)
            notes.Children.Add(new TextBlock { Text = vm.FormatText("FreedbSubmitPending", vm.PendingCount), TextWrapping = TextWrapping.Wrap });

        var dialog = new Window
        {
            Title = vm.Text("FreedbSubmitTitle"), Icon = Icon, Width = 720, SizeToContent = SizeToContent.Height,
            CanResize = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(18), Spacing = 10,
                Children =
                {
                    notes,
                    new StackPanel
                    {
                        Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8,
                        Children =
                        {
                            new TextBlock { Text = vm.Text("FreedbSubmitCategory"), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
                            category,
                            new TextBlock { Text = "DISCID " + discId, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Opacity = 0.8 }
                        }
                    },
                    new TextBlock { Text = vm.Text("FreedbSubmitEmail"), TextWrapping = TextWrapping.Wrap },
                    email,
                    status,
                    preview,
                    new StackPanel
                    {
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                        Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { test, send, close }
                    }
                }
            }
        };

        FreedbSubmission? prepared = null;
        IReadOnlyList<string> registered = [];
        var busy = false;
        var version = 0;
        using var closing = new CancellationTokenSource();
        dialog.Closed += (_, _) => closing.Cancel();

        var submitted = false;
        void UpdateButtons()
        {
            var ready = !busy && !submitted && prepared is not null && FreedbJapaneseSubmitter.IsValidEmail(email.Text?.Trim());
            test.IsEnabled = ready;
            send.IsEnabled = ready;
            category.IsEnabled = !busy;
        }

        string Describe(FreedbSubmission submission)
        {
            var text = submission.Existing is { } existing
                ? vm.FormatText("FreedbSubmitExisting", existing.Category, existing.Revision, submission.Revision)
                : vm.Text("FreedbSubmitNew");
            var others = registered.Where(name => name != submission.Category).ToArray();
            if (others.Length > 0) text += "\n" + vm.FormatText("FreedbSubmitOtherCategories", string.Join(", ", others));
            return text;
        }

        async Task<FreedbSubmission?> PrepareAsync()
        {
            var current = ++version;
            prepared = null;
            busy = true;
            UpdateButtons();
            status.Text = vm.Text("FreedbSubmitChecking");
            try
            {
                var result = await submitter.PrepareAsync(toc, values, (string)category.SelectedItem!, closing.Token);
                if (current != version) return null;
                prepared = result;
                preview.Text = result.Body;
                status.Text = Describe(result);
                return result;
            }
            catch (Exception ex) when (IsNetworkFailure(ex))
            {
                if (current == version) status.Text = vm.FormatText("FreedbSubmitReadFailed", ex.Message);
                return null;
            }
            finally
            {
                if (current == version) { busy = false; UpdateButtons(); }
            }
        }

        async Task SendAsync(FreedbSubmitMode mode)
        {
            var address = email.Text?.Trim() ?? "";
            if (!FreedbJapaneseSubmitter.IsValidEmail(address))
            {
                status.Text = vm.Text("FreedbSubmitEmailRequired");
                return;
            }
            if (prepared is not { } shown) return;
            RememberFreedbEmail(vm, address);
            if (mode == FreedbSubmitMode.Submit && !await ConfirmFreedbSubmitAsync(dialog, vm, shown)) return;
            // Read the server again: if the entry changed since the preview, show the new text instead of sending.
            var fresh = await PrepareAsync();
            if (fresh is null) return;
            if (fresh.Body != shown.Body)
            {
                status.Text = Describe(fresh) + "\n" + vm.Text("FreedbSubmitChanged");
                return;
            }
            busy = true;
            UpdateButtons();
            status.Text = vm.Text("FreedbSubmitSending");
            try
            {
                var result = await submitter.SubmitAsync(fresh, address, mode, closing.Token);
                if (!result.Success) status.Text = vm.FormatText("FreedbSubmitRejected", result.Message);
                else if (mode == FreedbSubmitMode.Test) status.Text = vm.FormatText("FreedbSubmitTestOk", result.Message);
                else
                {
                    submitted = true; // One revision per dialog: sending again could repeat the same revision.
                    status.Text = vm.FormatText("FreedbSubmitOk", result.Message);
                    vm.ShowStatusText(vm.Text("FreedbSubmitDone"));
                }
            }
            catch (Exception ex) when (IsNetworkFailure(ex))
            {
                status.Text = vm.FormatText("FreedbSubmitFailed", ex.Message);
                if (mode == FreedbSubmitMode.Submit)
                {
                    // The server may have taken it anyway; sending again could repeat the revision.
                    submitted = true;
                    status.Text += "\n" + vm.Text("FreedbSubmitUncertain");
                }
            }
            finally
            {
                busy = false;
                UpdateButtons();
            }
        }

        email.TextChanged += (_, _) => UpdateButtons();
        category.SelectionChanged += async (_, _) => { if (category.SelectedItem is string) await PrepareAsync(); };
        test.Click += async (_, _) => await SendAsync(FreedbSubmitMode.Test);
        send.Click += async (_, _) => await SendAsync(FreedbSubmitMode.Submit);
        close.Click += (_, _) => dialog.Close();
        dialog.Opened += async (_, _) =>
        {
            busy = true;
            UpdateButtons();
            status.Text = vm.Text("FreedbSubmitChecking");
            try
            {
                registered = await submitter.FindCategoriesAsync(toc, closing.Token);
                if (registered.Count > 0 && !Equals(category.SelectedItem, registered[0]))
                {
                    category.SelectedItem = registered[0]; // SelectionChanged prepares the preview.
                    return;
                }
            }
            catch (Exception ex) when (IsNetworkFailure(ex))
            {
                // The read below reports the problem; the category stays at its default.
            }
            await PrepareAsync();
        };
        await dialog.ShowDialog(this);
    }

    private Task<bool> ConfirmFreedbSubmitAsync(Window owner, MainWindowViewModel vm, FreedbSubmission submission)
    {
        var yes = new Button { Content = vm.Text("FreedbSubmitSend") };
        var no = new Button { Content = vm.Text("CancelLabel"), IsDefault = true, IsCancel = true };
        var dialog = new Window
        {
            Title = vm.Text("FreedbSubmitTitle"), Icon = Icon, Width = 480, SizeToContent = SizeToContent.Height,
            CanResize = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(18), Spacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        Text = vm.FormatText("FreedbSubmitConfirm", submission.Category, submission.DiscId, submission.Revision),
                        TextWrapping = TextWrapping.Wrap
                    },
                    new StackPanel
                    {
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                        Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { yes, no }
                    }
                }
            }
        };
        yes.Click += (_, _) => dialog.Close(true);
        no.Click += (_, _) => dialog.Close(false);
        dialog.Opened += (_, _) => no.Focus();
        return dialog.ShowDialog<bool>(owner);
    }

    private void RememberFreedbEmail(MainWindowViewModel vm, string address)
    {
        if (string.Equals(vm.FreedbSubmitEmail, address, StringComparison.Ordinal)) return;
        vm.FreedbSubmitEmail = address;
        try { SettingsStore.Save(SettingsStore.Load() with { FreedbSubmitEmail = address }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsNetworkFailure(Exception ex) =>
        ex is HttpRequestException or InvalidDataException or IOException or OperationCanceledException;
}
