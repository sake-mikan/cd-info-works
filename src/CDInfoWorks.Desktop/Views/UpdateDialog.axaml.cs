using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CDInfoWorks.Desktop.ViewModels;
using CDInfoWorks.Infrastructure.Updates;

namespace CDInfoWorks.Desktop.Views;

internal enum UpdateChoice { Later, Skip, Install }

/// <summary>What the user chose, and the verified download when they chose to install.</summary>
internal sealed record UpdateOutcome(UpdateChoice Choice, DownloadedUpdate? Download = null);

internal sealed partial class UpdateDialog : Window
{
    private readonly TaskCompletionSource<UpdateChoice> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal UpdateDialog() => InitializeComponent();

    /// <summary>Describes the release and, if the user agrees, downloads and verifies it with progress.</summary>
    /// <param name="startup">Offers "Skip this version" when the dialog was opened by the startup check.</param>
    /// <param name="installInPlace">False when this folder cannot be replaced: the ZIP is only downloaded.</param>
    internal async Task<UpdateOutcome> ShowAsync(Window owner, MainWindowViewModel vm, LatestRelease release, Version current,
        bool startup, bool installInPlace, Func<IProgress<UpdateProgress>, CancellationToken, Task<DownloadedUpdate>> download,
        CancellationToken token)
    {
        const double bytesPerMiB = 1024 * 1024;
        Title = vm.Text("UpdateTitle");
        Icon = owner.Icon;
        Intro.Text = vm.FormatText("UpdateAvailable", release.Version.ToString(3));
        CurrentLabel.Text = vm.Text("UpdateCurrentLabel");
        Current.Text = "v" + current.ToString(3);
        NewLabel.Text = vm.Text("UpdateNewLabel");
        New.Text = release.PublishedAt is { } published
            ? vm.FormatText("UpdatePublished", release.Version.ToString(3), published.ToLocalTime())
            : "v" + release.Version.ToString(3);
        SizeLabel.Text = vm.Text("UpdateSizeLabel");
        Size.Text = release.Package is { } package ? vm.FormatText("FfmpegSetupMiB", package.Size / bytesPerMiB) : "—";
        NotesLabel.Text = vm.Text("UpdateNotesLabel");
        Notes.Text = string.IsNullOrWhiteSpace(release.Notes) ? vm.Text("UpdateNoNotes") : release.Notes.Trim();
        PageLink.Content = vm.Text("UpdatePageLink");
        PageLink.NavigateUri = release.Page;
        var setup = release.Package?.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true;
        Hint.Text = vm.Text(!release.CanInstall ? "UpdateNoPackageHint" : !installInPlace ? "UpdateManualHint" :
            setup ? "UpdateSetupHint" : "UpdateInPlaceHint");
        Skip.Content = vm.Text("UpdateSkip");
        Skip.IsVisible = startup;
        Dismiss.Content = vm.Text("UpdateLater");
        Accept.Content = vm.Text(!release.CanInstall ? "UpdatePageLink" : installInPlace ? "UpdateInstall" : "UpdateDownloadOnly");

        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var receivingProgress = true;
        Closed += CancelDownload;
        var closed = ShowDialog(owner);
        try
        {
            UpdateChoice choice;
            using (token.Register(() => answer.TrySetResult(UpdateChoice.Later)))
                choice = await answer.Task;
            if (choice != UpdateChoice.Install || token.IsCancellationRequested) return new(choice);
            if (!release.CanInstall)
            {
                await Launcher.LaunchUriAsync(release.Page);
                return new(UpdateChoice.Later);
            }

            Accept.IsVisible = Skip.IsVisible = false;
            Hint.IsVisible = false;
            Status.IsVisible = true;
            Dismiss.Content = vm.CancelLabel;
            Stage.Text = vm.Text("UpdateConnecting");
            var progress = new Progress<UpdateProgress>(update =>
            {
                if (!receivingProgress || operation.IsCancellationRequested) return;
                Stage.Text = vm.Text(update.Stage switch
                {
                    UpdateStage.Verifying => "UpdateVerifying",
                    UpdateStage.Extracting => "UpdateExtracting",
                    _ => "UpdateDownloading"
                });
                var downloading = update.Stage == UpdateStage.Downloading;
                var length = update.ContentLength.GetValueOrDefault();
                var fraction = length > 0 ? Math.Min(1, (double)update.DownloadedBytes / length) : 0;
                TransferProgress.IsIndeterminate = !downloading || length <= 0;
                TransferProgress.Value = fraction * 100;
                Amount.IsVisible = downloading && length > 0;
                if (Amount.IsVisible)
                    Amount.Text = vm.FormatText("FfmpegSetupSize", fraction, update.DownloadedBytes / bytesPerMiB, length / bytesPerMiB);
            });
            try
            {
                var result = await Task.Run(() => download(progress, operation.Token), operation.Token);
                return operation.IsCancellationRequested ? new(UpdateChoice.Later) : new(UpdateChoice.Install, result);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException or
                InvalidDataException or JsonException or OperationCanceledException)
            {
                if (operation.IsCancellationRequested) return new(UpdateChoice.Later);
                receivingProgress = false;
                Stage.Text = vm.Text("UpdateFailed");
                TransferProgress.IsVisible = Amount.IsVisible = false;
                Dismiss.Content = vm.Text("TagClose");
                Dismiss.IsDefault = true;
                try { await closed.WaitAsync(token); }
                catch (OperationCanceledException) { }
                return new(UpdateChoice.Later);
            }
        }
        finally
        {
            receivingProgress = false;
            Closed -= CancelDownload;
            if (IsVisible) Close();
        }

        void CancelDownload(object? sender, EventArgs args)
        {
            answer.TrySetResult(UpdateChoice.Later);
            operation.Cancel();
        }
    }

    /// <summary>A short message with a Close button, for "up to date" and errors.</summary>
    internal static async Task ShowMessageAsync(Window owner, MainWindowViewModel vm, string message, string? title = null)
    {
        var close = new Button
        {
            Content = vm.Text("TagClose"), Classes = { "studio" }, IsDefault = true, IsCancel = true,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right
        };
        var dialog = new Window
        {
            Title = title ?? vm.Text("UpdateTitle"), Icon = owner.Icon, Width = 440, SizeToContent = SizeToContent.Height,
            CanResize = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(18), Spacing = 12,
                Children = { new SelectableTextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, close }
            }
        };
        close.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(owner);
    }

    private void AcceptUpdate(object? sender, RoutedEventArgs e) => answer.TrySetResult(UpdateChoice.Install);
    private void SkipVersion(object? sender, RoutedEventArgs e) => answer.TrySetResult(UpdateChoice.Skip);
    private void CloseDialog(object? sender, RoutedEventArgs e) => Close();
}
