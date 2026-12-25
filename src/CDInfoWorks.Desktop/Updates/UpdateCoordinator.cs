using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using CDInfoWorks.Desktop.Settings;
using CDInfoWorks.Desktop.ViewModels;
using CDInfoWorks.Desktop.Views;
using CDInfoWorks.Infrastructure.Updates;

namespace CDInfoWorks.Desktop.Updates;

/// <summary>Checks GitHub for a newer release at startup or from the Help menu, and installs it after asking.</summary>
internal sealed class UpdateCoordinator(AppUpdateClient client, MainWindow window, MainWindowViewModel vm, Action shutdown)
{
    private static readonly TimeSpan StartupInterval = TimeSpan.FromHours(20);
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(30);
#if CDINFOWORKS_ACCURATERIP
    private const bool LocalVerification = false;
#else
    private const bool LocalVerification = true;
#endif
    internal static Version Current { get; } = typeof(UpdateCoordinator).Assembly.GetName().Version is { } version
        ? new Version(version.Major, version.Minor, Math.Max(0, version.Build)) : new Version(0, 0, 0);
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(20);
    private bool active;

    /// <summary>Quietly checks at most once a day. Only a newer release that was not skipped is shown.</summary>
    internal async Task CheckAtStartupAsync(CancellationToken token)
    {
        if (!vm.CheckForUpdates || active ||
            vm.LastUpdateCheck is { } last && DateTimeOffset.UtcNow - last is var elapsed && elapsed >= TimeSpan.Zero && elapsed < StartupInterval)
            return;
        active = true;
        try
        {
            var release = await FindAsync(token);
            Remember(settings => settings with { LastUpdateCheck = DateTimeOffset.UtcNow }, () => vm.LastUpdateCheck = DateTimeOffset.UtcNow);
            if (release is null || release.Version <= Current || release.Version.ToString(3) == vm.SkippedUpdateVersion) return;
            await OfferAsync(release, startup: true, token);
        }
        catch (Exception ex) when (IsCheckFailure(ex, token)) { }
        finally { active = false; }
    }

    /// <summary>Help → Check for updates: always reports the result.</summary>
    internal async Task CheckNowAsync(CancellationToken token)
    {
        if (active) return;
        active = true;
        try
        {
            vm.ShowStatusText(vm.Text("UpdateChecking"));
            LatestRelease? release;
            try { release = await FindAsync(token); }
            catch (Exception ex) when (IsCheckFailure(ex, token))
            {
                vm.ShowStatusText(vm.Text("UpdateCheckFailed"));
                await UpdateDialog.ShowMessageAsync(window, vm, vm.Text("UpdateCheckFailed"));
                return;
            }
            Remember(settings => settings with { LastUpdateCheck = DateTimeOffset.UtcNow }, () => vm.LastUpdateCheck = DateTimeOffset.UtcNow);
            if (release is null || release.Version <= Current)
            {
                var message = vm.FormatText("UpdateUpToDate", Current.ToString(3));
                vm.ShowStatusText(message);
                await UpdateDialog.ShowMessageAsync(window, vm, message);
                return;
            }
            vm.ShowStatusText(vm.FormatText("UpdateAvailable", release.Version.ToString(3)));
            await OfferAsync(release, startup: false, token);
        }
        finally { active = false; }
    }

    /// <summary>Reports the result of an update that the previous run started.</summary>
    /// <remarks>A dialog, because reading the disc at startup soon replaces the status line.</remarks>
    internal async Task ReportPreviousRunAsync(string[] args)
    {
        var message = args.Contains(UpdateApplier.UpdatedArgument) ? vm.FormatText("UpdateCompleted", Current.ToString(3)) :
            args.Contains(UpdateApplier.FailedArgument) ? vm.FormatText("UpdateRolledBack", UpdateApplier.LogPath) : null;
        if (message is null) return;
        vm.ShowStatusText(message);
        await UpdateDialog.ShowMessageAsync(window, vm, message);
    }

    private async Task<LatestRelease?> FindAsync(CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(CheckTimeout);
        var release = await client.GetLatestAsync(LocalVerification, deadline.Token, UpdateApplier.InstalledBySetup);
        // Only Windows packages are published so far: elsewhere the dialog offers the release page instead.
        return OperatingSystem.IsWindows() || release is null ? release : release with { Package = null, Checksum = null };
    }

    private async Task OfferAsync(LatestRelease release, bool startup, CancellationToken token)
    {
        var target = AppContext.BaseDirectory;
        var installInPlace = UpdateInstaller.IsInstallation(target) && UpdateInstaller.CanWrite(target);
        var owner = window.OwnedWindows.LastOrDefault(owned => owned.IsActive) ?? window;
        var outcome = await new UpdateDialog().ShowAsync(owner, vm, release, Current, startup, installInPlace,
            (progress, cancellation) => client.DownloadAsync(release, UpdateApplier.WorkDirectory, progress, cancellation), token);
        if (outcome.Choice == UpdateChoice.Skip)
        {
            var version = release.Version.ToString(3);
            Remember(settings => settings with { SkippedUpdateVersion = version }, () => vm.SkippedUpdateVersion = version);
            return;
        }
        if (outcome.Download is not { } download || token.IsCancellationRequested) return;
        if (!installInPlace)
        {
            await SaveForManualInstallAsync(download);
            return;
        }
        // At startup the disc in the drive is still being looked up; that ends by itself, unlike a rip.
        var idle = await BecomesTrueAsync(() => !vm.IsBusy, IdleTimeout, token);
        if (token.IsCancellationRequested) return;
        if (!idle)
        {
            await UpdateDialog.ShowMessageAsync(window, vm, vm.Text("UpdateBusy"));
            return;
        }
        try
        {
            if (download.IsSetup) UpdateApplier.StartSetup(download.ArchivePath);
            else UpdateApplier.StartUpdater(download.PackageDirectory, target);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            await UpdateDialog.ShowMessageAsync(window, vm, vm.Text("UpdateStartFailed"));
            return;
        }
        shutdown();
    }

    internal static async Task<bool> BecomesTrueAsync(Func<bool> condition, TimeSpan timeout, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        while (!condition())
        {
            if (token.IsCancellationRequested || Stopwatch.GetElapsedTime(started) >= timeout) return false;
            await Task.Delay(TimeSpan.FromMilliseconds(200), CancellationToken.None);
        }
        return true;
    }

    private async Task SaveForManualInstallAsync(DownloadedUpdate download)
    {
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var saved = download.ArchivePath;
        try
        {
            if (Directory.Exists(downloads))
            {
                var destination = Path.Combine(downloads, Path.GetFileName(download.ArchivePath));
                File.Copy(download.ArchivePath, destination, overwrite: true);
                saved = destination;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        try
        {
            var explorer = new ProcessStartInfo("explorer.exe", $"/select,\"{saved}\"") { UseShellExecute = false };
            using var process = Process.Start(explorer);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { }
        await UpdateDialog.ShowMessageAsync(window, vm, vm.FormatText("UpdateSaved", saved));
    }

    private void Remember(Func<DesktopSettings, DesktopSettings> change, Action apply)
    {
        apply();
        try { window.SettingsStore.Save(change(window.SettingsStore.Load())); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsCheckFailure(Exception ex, CancellationToken token) => !token.IsCancellationRequested &&
        ex is HttpRequestException or InvalidDataException or JsonException or IOException or OperationCanceledException;
}
