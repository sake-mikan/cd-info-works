using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CDInfoWorks.Desktop.Localization;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Desktop.Settings;
using CDInfoWorks.Desktop.Updates;
using CDInfoWorks.Desktop.ViewModels;
using CDInfoWorks.Desktop.Views;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Exporting;
using CDInfoWorks.Infrastructure.Metadata.MusicBrainz;
using CDInfoWorks.Infrastructure.Networking;
using CDInfoWorks.Infrastructure.Ripping;
using CDInfoWorks.Infrastructure.Updates;
using CDInfoWorks.Platform.Windows;
using CDInfoWorks.Platform.Linux.Discs;
using CDInfoWorks.Platform.Mac.Discs;
using CDInfoWorks.Platform.Windows.Discs;

namespace CDInfoWorks.Desktop;

public partial class App : Avalonia.Application
{
    internal static MusicBrainzProvider CreateMusicBrainzProvider(HttpClient http, string version) =>
        new(http, new("https://cdinfo-master.com/contact/", Version: version));

    public override void Initialize() => AvaloniaXamlLoader.Load(this);
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            DesktopPaths.ImportLegacyPreferences(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            // Providers explicitly control redirects. No cookies are needed.
            var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                { Timeout = Timeout.InfiniteTimeSpan };
            var updates = new HttpClient(new HttpClientHandler { UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };
            var startup = new CancellationTokenSource();
            var setup = OperatingSystem.IsWindows() && System.Runtime.InteropServices.RuntimeInformation.OSArchitecture ==
                System.Runtime.InteropServices.Architecture.X64 ? new FfmpegSetup(updates,
                    Path.Combine(AppContext.BaseDirectory, "tools"),
                    Path.Combine(DesktopPaths.UserRoot, "encoders"),
                    Path.Combine(DesktopPaths.LegacyUserRoot, "encoders")) : null;
            var window = new MainWindow();
            var settings = window.SettingsStore.Load();
#if CDINFOWORKS_ACCURATERIP
            var accurateRipAgent = ApplicationUserAgent.Create(typeof(App).Assembly.GetName().Version!.ToString(3));
            IAccurateRipVerifier verifier = new AccurateRipVerifier(http, accurateRipAgent);
            Func<CdDrive, CancellationToken, Task<int?>> findOffset = new DriveOffsetLookup(http, accurateRipAgent).FindAsync;
#else
            IAccurateRipVerifier? verifier = null;
            Func<CdDrive, CancellationToken, Task<int?>>? findOffset = null;
#endif
            var artwork = new CoverArtArchive(http);
            var appVersion = typeof(App).Assembly.GetName().Version!.ToString(3);
            ICdAudioSource? audioSource = OperatingSystem.IsWindows() ? new WindowsCdAudioSource() :
                OperatingSystem.IsLinux() ? new LinuxCdAudioSource() :
                OperatingSystem.IsMacOS() ? new MacCdAudioSource() : null;
            ICdDriveService? drives = OperatingSystem.IsWindows() ? new WindowsCdDriveService() :
                OperatingSystem.IsLinux() ? new LinuxCdDriveService() :
                OperatingSystem.IsMacOS() ? new MacCdDriveService() : null;
            var ripper = audioSource is null ? null : new RepeatedReadRipper(audioSource);
            var vm = new MainWindowViewModel(drives,
                () => CreateMusicBrainzProvider(http, appVersion), DiscIdentifiers.MusicBrainz,
                code =>
                {
                    // Writing inside a macOS app bundle would break its signature.
                    var folder = Path.Combine(OperatingSystem.IsMacOS() ? DesktopPaths.UserRoot : AppContext.BaseDirectory, "logs");
                    Directory.CreateDirectory(folder);
                    File.AppendAllText(Path.Combine(folder, "desktop.log"), $"{DateTimeOffset.UtcNow:O} {code}{Environment.NewLine}");
                }, new FreedbJapaneseProvider(http, appVersion),
                ripper,
                verifier, async title =>
                {
                    var folders = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
                    return folders.FirstOrDefault()?.TryGetLocalPath();
                }, async title =>
                {
                    var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                    {
                        Title = title,
                        AllowMultiple = false,
                        FileTypeFilter = [new FilePickerFileType("CD Info Works (rip.json)") { Patterns = ["rip.json"] }]
                    });
                    return files.FirstOrDefault()?.TryGetLocalPath();
                }, new FfmpegAlbumExporter(artwork, setup,
                    OperatingSystem.IsWindows() ? WindowsMediaLosslessEncoder.EncodeAsync : null), findOffset,
                OperatingSystem.IsWindows() ? ReadPlayerMetadataAsync : null, artwork, ripper,
                new CdInfoMasterProvider(http, Uri.TryCreate(DesktopPaths.EnvironmentValue("CDINFO_MASTER_API"),
                    UriKind.Absolute, out var masterUrl) ? masterUrl : new("https://cdinfo-master.com")));
            vm.ApplySettings(settings);
            // Linux and macOS have no FFmpeg download: use the one installed with the system's package manager.
            if (!OperatingSystem.IsWindows() && string.IsNullOrWhiteSpace(vm.FfmpegPath) && FindOnPath("ffmpeg") is { } systemFfmpeg)
                vm.FfmpegPath = systemFfmpeg;
            RequestedThemeVariant = DesktopThemes.VariantFor(vm.ThemeId);
            UiFonts.Fallbacks.Use(vm.Language);
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(MainWindowViewModel.ThemeId))
                    RequestedThemeVariant = DesktopThemes.VariantFor(vm.ThemeId);
                // An empty name means that everything changed, as when the display language does.
                if (string.IsNullOrEmpty(args.PropertyName)) UiFonts.Fallbacks.Use(vm.Language);
            };
            vm.ChoicesStore = CDInfoWorks.Desktop.Settings.DiscChoicesStore.ForCurrentUser();
            if (OperatingSystem.IsWindows())
            {
                vm.ReadSavedPlayerMetadata = (toc, token) => ReadPlayerMetadataAsync(null, toc, token);
                vm.PlayerLocation = () => Directory.Exists(Path.Combine(PlayerRoot(), "discdata")) ? PlayerRoot() :
                    PlayerIniPaths().FirstOrDefault(File.Exists);
                vm.PlayerDriveChangeNotice = window.ShowPlayerDriveChangeNotice;
                vm.CompletionSound = WindowsSystemSounds.PlayCompleted;
                vm.EjectMediaAsync = WindowsCdDriveService.EjectAsync;
                vm.TrackPlayback = new WindowsCdTrackPlayback(new WindowsCdAudioSource());
                vm.ConfirmMusicCenterRecycle = window.ConfirmMusicCenterRecycleAsync;
                vm.RecycleMusicCenterFiles = WindowsRecycleBin.MoveImportedAudioAsync;
            }
            else if (OperatingSystem.IsLinux())
            {
                vm.EjectMediaAsync = LinuxCdDriveService.EjectAsync;
            }
            else if (OperatingSystem.IsMacOS())
            {
                vm.EjectMediaAsync = MacCdDriveService.EjectAsync;
            }
            if (setup is not null)
            {
                vm.EncoderSetup = setup;
                // Every download first shows the size and asks: at startup, when saving, and from Encoder settings.
                vm.ProvisionEncoder = (useLocalAppData, token) => ProvideFfmpegAsync(FfmpegPrompt.Settings, useLocalAppData, token);
                vm.RequireEncoder = (useLocalAppData, token) => ProvideFfmpegAsync(FfmpegPrompt.Required, useLocalAppData, token);
                async Task<string> ProvideFfmpegAsync(FfmpegPrompt prompt, bool useLocalAppData, CancellationToken token)
                {
                    var existing = setup.GetPath(useLocalAppData);
                    if (File.Exists(existing)) return existing;
                    var result = await Dispatcher.UIThread.InvokeAsync(() => new FfmpegSetupDialog().DownloadAsync(
                        window.OwnedWindows.LastOrDefault(owned => owned.IsActive) ?? window, vm, setup, useLocalAppData, prompt, token));
                    token.ThrowIfCancellationRequested();
                    return result switch
                    {
                        true => setup.GetPath(useLocalAppData),
                        false => throw new AlbumExportException(ExportError.FfmpegDownloadFailed),
                        null => throw new AlbumExportException(ExportError.FfmpegDownloadDeclined)
                    };
                }
            }
            vm.RememberOutputDirectory = window.SettingsStore.RememberOutputDirectory;
            var updateApi = Uri.TryCreate(DesktopPaths.EnvironmentValue("UPDATE_API"), UriKind.Absolute, out var testApi) &&
                (testApi.Scheme == Uri.UriSchemeHttps || testApi.IsLoopback) ? testApi : null;
            var updater = new UpdateCoordinator(new AppUpdateClient(updates, ApplicationUserAgent.Create(appVersion), updateApi),
                window, vm, () => desktop.Shutdown());
            window.CheckForUpdatesAsync = () => updater.CheckNowAsync(startup.Token);
            window.FreedbSubmitter = new FreedbJapaneseSubmitter(http, appVersion);
            var playerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            (string? Path, DateTime LastWrite, long Length)[]? playerStamps = null;
            var playerPolling = false;
            var exiting = false;
            playerTimer.Tick += CheckPlayerMetadata;
            window.DataContext = vm;
            window.Opened += OnOpened;
            desktop.MainWindow = window;
            desktop.Exit += (_, _) =>
            {
                exiting = true;
                startup.Cancel();
                startup.Dispose();
                updates.Dispose();
                playerTimer.Stop();
                vm.StopCoverPreview();
                vm.StopPlayback();
                vm.CancelCommand.Execute(null);
                http.Dispose();
            };

            async void OnOpened(object? sender, EventArgs args)
            {
                window.Opened -= OnOpened;
                _ = StartupDialogsAsync(startup.Token);
                _ = UpdateApplier.CleanUpAsync(startup.Token).ContinueWith(_ => { }, TaskScheduler.Default);
                if (OperatingSystem.IsWindows()) playerStamps = await Task.Run(() => PlayerStamps(null));
                if (exiting) return;
                if (vm.RefreshDrivesCommand.CanExecute(null))
                    await vm.RefreshDrivesCommand.ExecuteAsync(null);
                if (!exiting && OperatingSystem.IsWindows()) playerTimer.Start();
            }

            // One dialog at a time: FFmpeg first, then a newer version if there is one.
            async Task StartupDialogsAsync(CancellationToken token)
            {
                await updater.ReportPreviousRunAsync(desktop.Args ?? []);
                if (setup is not null) await PrepareEncoderAsync(setup, token);
                if (!exiting && !token.IsCancellationRequested) await updater.CheckAtStartupAsync(token);
            }

            async Task PrepareEncoderAsync(FfmpegSetup installer, CancellationToken token)
            {
                if (!string.IsNullOrWhiteSpace(vm.FfmpegPath) || vm.AutomaticallyInstalledFfmpeg is not null) return;
                if (vm.SkipFfmpegStartupPrompt) { vm.ShowEncoderSetupStatus("FfmpegNotSetUp"); return; }
                var dialog = new FfmpegSetupDialog();
                var result = await dialog.DownloadAsync(window, vm, installer, vm.UseLocalAppDataForFfmpeg, FfmpegPrompt.Startup, token);
                if (dialog.DontAskAtStartup)
                {
                    vm.SkipFfmpegStartupPrompt = true;
                    try { window.SettingsStore.Save(window.SettingsStore.Load() with { SkipFfmpegStartupPrompt = true }); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                if (!exiting) vm.ShowEncoderSetupStatus(result switch { false => "FfmpegAutoFailed", null => "FfmpegDeclined", _ => null });
            }

            async void CheckPlayerMetadata(object? sender, EventArgs args)
            {
                if (playerPolling || vm.IsBusy || vm.IsPlaying || exiting) return;
                playerPolling = true;
                try
                {
                    var discId = vm.PlayerDiscId;
                    var driveId = vm.SelectedDrive?.Id;
                    var current = await Task.Run(() => PlayerStamps(discId));
                    if (!exiting && !vm.IsBusy && discId == vm.PlayerDiscId && driveId == vm.SelectedDrive?.Id &&
                        !current.SequenceEqual(playerStamps!) && await vm.ReloadPlayerMetadataAsync())
                        playerStamps = current;
                }
                finally { playerPolling = false; }
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static async Task<CDInfoWorks.Domain.Metadata.MetadataCandidate?> ReadPlayerMetadataAsync(
        CDInfoWorks.Domain.Discs.CdDrive? drive, CDInfoWorks.Domain.Discs.DiscToc toc, CancellationToken token)
    {
        var paths = PlayerIniPaths().Where(File.Exists).ToArray();
        try
        {
            if (await PlayerDiscData.FindAsync(PlayerRoot(), toc, token) is { } match) return match;
        }
        catch (Exception ex) when (paths.Length != 0 && ex is (IOException or InvalidDataException or UnauthorizedAccessException))
        {
            // A readable legacy export is useful while Player is writing its per-disc file.
        }
        if (paths.Length == 0) return null;
        string? volumeLabel = null;
        try { if (drive is not null) volumeLabel = await Task.Run(() => new DriveInfo(drive.Id.Value).VolumeLabel, token); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        foreach (var path in paths)
        {
            var match = await CdPlayerIni.FindAsync(path, toc, volumeLabel, token);
            if (match is not null) return match;
        }
        return null;
    }

    private static IEnumerable<string> PlayerIniPaths()
    {
        if (DesktopPaths.EnvironmentValue("CDPLAYER_INI") is { } configured &&
            Path.IsPathFullyQualified(configured)) yield return configured;
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VirtualStore", "Windows", "cdplayer.ini");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "cdplayer.ini");
    }

    private static string PlayerRoot()
    {
        var configured = DesktopPaths.EnvironmentValue("PLAYER_DATA");
        return configured is not null && Path.IsPathFullyQualified(configured) ? configured :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Player");
    }

    private static (string? Path, DateTime LastWrite, long Length)[] PlayerStamps(string? discId)
    {
        var root = PlayerRoot();
        var paths = PlayerIniPaths().Concat([PlayerDiscData.GenreFile(root), discId is null
            ? Path.Combine(root, "discdata") : PlayerDiscData.DiscFile(root, discId)]);
        return paths.Select(PathStamp).ToArray();
    }

    private static (string? Path, DateTime LastWrite, long Length) PathStamp(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (file.Exists) return (path, file.LastWriteTimeUtc, file.Length);
            var directory = new DirectoryInfo(path);
            if (directory.Exists) return (path, directory.LastWriteTimeUtc, -1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return (null, DateTime.MinValue, -1);
    }

    private static string? FindOnPath(string name) =>
        FfmpegAlbumExporter.SearchFolders().Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
}
