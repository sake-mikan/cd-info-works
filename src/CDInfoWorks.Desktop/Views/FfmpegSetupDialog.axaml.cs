using Avalonia.Controls;
using Avalonia.Interactivity;
using CDInfoWorks.Desktop.ViewModels;
using CDInfoWorks.Infrastructure.Exporting;

namespace CDInfoWorks.Desktop.Views;

/// <summary>Why FFmpeg is being offered: at startup (with "Don't show this again"), because saving needs it, or from Encoder settings.</summary>
internal enum FfmpegPrompt { Startup, Required, Settings }

internal sealed partial class FfmpegSetupDialog : Window
{
    private readonly TaskCompletionSource<bool> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal FfmpegSetupDialog() => InitializeComponent();

    /// <summary>True when the user ticked "Don't show this again" in the startup prompt.</summary>
    internal bool DontAskAtStartup => SkipAtStartup.IsVisible && SkipAtStartup.IsChecked == true;

    /// <summary>Asks first, showing the download size, then downloads FFmpeg with progress.</summary>
    /// <returns>True when FFmpeg was installed, false when the download failed, null when the user declined or cancelled.</returns>
    internal async Task<bool?> DownloadAsync(Window owner, MainWindowViewModel vm, FfmpegSetup installer,
        bool useLocalAppData, FfmpegPrompt prompt, CancellationToken token)
    {
        const double bytesPerMiB = 1024 * 1024;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var receivingProgress = true;
        Title = vm.Text(prompt == FfmpegPrompt.Required ? "FfmpegRequiredTitle" : "FfmpegSetupTitle");
        Icon = owner.Icon;
        Intro.Text = vm.Text(prompt == FfmpegPrompt.Required ? "FfmpegRequiredIntro" : "FfmpegSetupConsent");
        SkipAtStartup.Content = vm.Text("FfmpegSkipAtStartup");
        SkipAtStartup.IsVisible = prompt == FfmpegPrompt.Startup;
        DownloadSizeLabel.Text = vm.Text("FfmpegSetupDownloadSizeLabel");
        DownloadSize.Text = vm.FormatText("FfmpegSetupMiB", FfmpegSetup.DownloadBytes / bytesPerMiB);
        InstalledSizeLabel.Text = vm.Text("FfmpegSetupInstalledSizeLabel");
        InstalledSize.Text = vm.FormatText("FfmpegSetupMiB", FfmpegSetup.InstalledBytes / bytesPerMiB);
        SourceLabel.Text = vm.Text("FfmpegSetupSourceLabel");
        Source.Text = vm.FormatText("FfmpegSetupSource", FfmpegSetup.Version);
        DestinationLabel.Text = vm.Text("FfmpegSetupDestinationLabel");
        Destination.Text = installer.GetPath(useLocalAppData);
        Accept.Content = vm.Text("FfmpegSetupAccept");
        Dismiss.Content = vm.CancelLabel;
        Closed += CancelDownload;
        var closed = ShowDialog(owner);
        try
        {
            using (token.Register(() => answer.TrySetResult(false)))
                if (!await answer.Task || token.IsCancellationRequested) return null;
        }
        finally
        {
            if (token.IsCancellationRequested && IsVisible) Close();
        }

        Intro.Text = vm.Text("FfmpegSetupIntro");
        Consent.IsVisible = Accept.IsVisible = SkipAtStartup.IsEnabled = false;
        Status.IsVisible = true;
        Stage.Text = vm.Text("FfmpegSetupConnecting");
        var progress = new Progress<FfmpegSetupProgress>(update =>
        {
            if (!receivingProgress || operation.IsCancellationRequested) return;
            Stage.Text = update.Stage switch
            {
                FfmpegSetupStage.Verifying => vm.Text("FfmpegSetupVerifying"),
                FfmpegSetupStage.Installing => vm.Text("FfmpegSetupInstalling"),
                _ => vm.Text("FfmpegSetupDownloading")
            };
            var downloading = update.Stage == FfmpegSetupStage.Downloading;
            var length = update.ContentLength.GetValueOrDefault();
            var fraction = length > 0 ? Math.Min(1, (double)update.DownloadedBytes / length) : 0;
            TransferProgress.IsIndeterminate = !downloading || length <= 0;
            TransferProgress.Value = fraction * 100;
            Amount.IsVisible = downloading;
            if (downloading)
                Amount.Text = length > 0
                    ? vm.FormatText("FfmpegSetupSize", fraction, update.DownloadedBytes / bytesPerMiB, length / bytesPerMiB)
                    : vm.FormatText("FfmpegSetupSizeUnknown", update.DownloadedBytes / bytesPerMiB);
        });
        try
        {
            await Task.Run(() => installer.EnsureAsync(useLocalAppData, operation.Token, progress), operation.Token);
            return operation.IsCancellationRequested ? null : true;
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (operation.IsCancellationRequested) return null;
            receivingProgress = false;
            Stage.Text = vm.Text("FfmpegAutoFailed");
            TransferProgress.IsVisible = Amount.IsVisible = false;
            Dismiss.Content = vm.Text("TagClose");
            Dismiss.IsDefault = true;
            try { await closed.WaitAsync(token); }
            catch (OperationCanceledException) { return null; }
            return false;
        }
        finally
        {
            receivingProgress = false;
            Closed -= CancelDownload;
            if (IsVisible) Close();
        }

        void CancelDownload(object? sender, EventArgs args)
        {
            answer.TrySetResult(false);
            operation.Cancel();
        }
    }

    private void AcceptDownload(object? sender, RoutedEventArgs e) => answer.TrySetResult(true);

    private void CloseDialog(object? sender, RoutedEventArgs e) => Close();
}
