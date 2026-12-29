using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using CDInfoWorks.Desktop.Settings;
using CDInfoWorks.Desktop.ViewModels;
using CDInfoWorks.Infrastructure.Updates;

namespace CDInfoWorks.Tests;

public sealed class AppUpdateTests
{
    private static readonly Uri Api = AppUpdateClient.DefaultLatestReleaseApi;
    private const string Download = "https://github.com/sake-mikan/cd-info-works/releases/download/v1/";
    // The test package carries the app's own file version, as a published ZIP does.
    private static readonly Version AppVersion = typeof(MainWindowViewModel).Assembly.GetName().Version is { } v
        ? new(v.Major, v.Minor, v.Build) : throw new InvalidOperationException();
    private static readonly string PackageName = AppUpdateClient.PackageName(AppVersion, localVerification: false);

    private static string ReleaseJson(string tag = "v1.0.0", bool prerelease = false, string? packageDigest = null,
        string host = "https://github.com") => $$"""
        {
          "tag_name": "{{tag}}", "draft": false, "prerelease": {{(prerelease ? "true" : "false")}},
          "html_url": "{{host}}/sake-mikan/cd-info-works/releases/tag/{{tag}}",
          "published_at": "2026-12-07T01:00:00Z", "body": "Release notes",
          "assets": [
            { "name": "CDInfoWorks-1.0.0-win-x64.zip", "size": 100,
              "browser_download_url": "{{host}}/sake-mikan/cd-info-works/releases/download/{{tag}}/CDInfoWorks-1.0.0-win-x64.zip",
              "digest": {{(packageDigest is null ? "null" : $"\"sha256:{packageDigest}\"")}} },
            { "name": "CDInfoWorks-1.0.0-win-x64.zip.sha256", "size": 97,
              "browser_download_url": "{{host}}/sake-mikan/cd-info-works/releases/download/{{tag}}/CDInfoWorks-1.0.0-win-x64.zip.sha256" },
            { "name": "CDInfoWorks-1.0.0-win-x64-no-accuraterip.zip", "size": 90,
              "browser_download_url": "{{host}}/sake-mikan/cd-info-works/releases/download/{{tag}}/CDInfoWorks-1.0.0-win-x64-no-accuraterip.zip" }
          ]
        }
        """;

    [Fact]
    public void AnInstalledCopyPrefersTheSetupAndFallsBackToTheZip()
    {
        var withSetup = ReleaseJson().Replace("""
            { "name": "CDInfoWorks-1.0.0-win-x64-no-accuraterip.zip",
            """, $$"""
            { "name": "CDInfoWorks-1.0.0-win-x64-setup.exe", "size": 120,
              "browser_download_url": "{{Download}}CDInfoWorks-1.0.0-win-x64-setup.exe" },
            { "name": "CDInfoWorks-1.0.0-win-x64-setup.exe.sha256", "size": 103,
              "browser_download_url": "{{Download}}CDInfoWorks-1.0.0-win-x64-setup.exe.sha256" },
            { "name": "CDInfoWorks-1.0.0-win-x64-no-accuraterip.zip",
            """);
        Assert.Contains("setup.exe.sha256", withSetup);
        var setup = AppUpdateClient.ParseRelease(Encoding.UTF8.GetBytes(withSetup), false, Api, setup: true)!;
        Assert.Equal("CDInfoWorks-1.0.0-win-x64-setup.exe", setup.Package!.Name);
        Assert.Equal("CDInfoWorks-1.0.0-win-x64-setup.exe.sha256", setup.Checksum!.Name);
        Assert.Equal("CDInfoWorks-1.0.0-win-x64.zip",
            AppUpdateClient.ParseRelease(Encoding.UTF8.GetBytes(withSetup), false, Api)!.Package!.Name);
        Assert.Equal("CDInfoWorks-1.0.0-win-x64.zip",
            AppUpdateClient.ParseRelease(Encoding.UTF8.GetBytes(ReleaseJson()), false, Api, setup: true)!.Package!.Name);
        Assert.Equal("CDInfoWorks-1.0.0-win-x64-no-accuraterip-setup.exe", AppUpdateClient.PackageName(new(1, 0, 0), true, setup: true));
    }

    [Fact]
    public void TheLatestReleaseIsReadWithTheAssetsForThisBuild()
    {
        var digest = new string('a', 64);
        var release = AppUpdateClient.ParseRelease(Encoding.UTF8.GetBytes(ReleaseJson(packageDigest: digest.ToUpperInvariant())), false, Api)!;
        Assert.Equal(new Version(1, 0, 0), release.Version);
        Assert.Equal("CDInfoWorks-1.0.0-win-x64.zip", release.Package!.Name);
        Assert.Equal(100, release.Package.Size);
        Assert.Equal(digest, release.Package.Sha256);
        Assert.Equal("CDInfoWorks-1.0.0-win-x64.zip.sha256", release.Checksum!.Name);
        Assert.True(release.CanInstall);
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 1, 0, 0, TimeSpan.Zero), release.PublishedAt);

        var local = AppUpdateClient.ParseRelease(Encoding.UTF8.GetBytes(ReleaseJson()), true, Api)!;
        Assert.Equal("CDInfoWorks-1.0.0-win-x64-no-accuraterip.zip", local.Package!.Name);
        Assert.False(local.CanInstall); // No checksum file was published for that build.
    }

    [Fact]
    public void PrereleasesUnknownTagsAndForeignLinksAreNotOffered()
    {
        Assert.Null(AppUpdateClient.ParseRelease(Encoding.UTF8.GetBytes(ReleaseJson(prerelease: true)), false, Api));
        Assert.Null(AppUpdateClient.ParseRelease(Encoding.UTF8.GetBytes(ReleaseJson(tag: "nightly")), false, Api));
        Assert.Throws<InvalidDataException>(() =>
            AppUpdateClient.ParseRelease(Encoding.UTF8.GetBytes(ReleaseJson(host: "https://example.com")), false, Api));
        // A local test server may replace GitHub only for its own links.
        var local = new Uri("http://127.0.0.1:8123/latest");
        var release = AppUpdateClient.ParseRelease(Encoding.UTF8.GetBytes(ReleaseJson(host: "http://127.0.0.1:8123")), false, local)!;
        Assert.True(release.CanInstall);
        Assert.Throws<InvalidDataException>(() =>
            AppUpdateClient.ParseRelease(Encoding.UTF8.GetBytes(ReleaseJson(host: "http://127.0.0.1:9999")), false, local));
    }

    [Fact]
    public void TheChecksumFileMustNameThePackage()
    {
        var hash = new string('b', 64);
        Assert.Equal(hash, AppUpdateClient.ParseChecksum($"{hash.ToUpperInvariant()} *CDInfoWorks-1.0.0-win-x64.zip\r\n", "CDInfoWorks-1.0.0-win-x64.zip"));
        Assert.Equal(hash, AppUpdateClient.ParseChecksum($"{hash}  CDInfoWorks-1.0.0-win-x64.zip", "CDInfoWorks-1.0.0-win-x64.zip"));
        Assert.Null(AppUpdateClient.ParseChecksum($"{hash}  other.zip", "CDInfoWorks-1.0.0-win-x64.zip"));
        Assert.Null(AppUpdateClient.ParseChecksum("not-a-hash  CDInfoWorks-1.0.0-win-x64.zip", "CDInfoWorks-1.0.0-win-x64.zip"));
    }

    [Fact]
    public async Task ADownloadedPackageIsVerifiedAndExtracted()
    {
        using var work = new TemporaryFolder();
        var zip = CreatePackage(work.Path);
        var hash = Convert.ToHexStringLower(SHA256.HashData(zip));
        var release = Release(zip.Length, hash);
        using var http = new HttpClient(Serve(zip, $"{hash} *{PackageName}\r\n"));
        var client = new AppUpdateClient(http, TestAgent.Value);
        var progress = new List<UpdateStage>();

        var result = await client.DownloadAsync(release, Path.Combine(work.Path, "updates"), new SyncProgress(p => progress.Add(p.Stage)), CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(result.PackageDirectory, AppUpdateClient.ExecutableName)));
        Assert.Equal("ja", File.ReadAllText(Path.Combine(result.PackageDirectory, "Language", "ja.json")));
        Assert.Equal(zip, File.ReadAllBytes(result.ArchivePath));
        Assert.Equal([UpdateStage.Downloading, UpdateStage.Verifying, UpdateStage.Extracting], progress.Distinct());
    }

    [Fact]
    public async Task ATamperedPackageIsRejected()
    {
        using var work = new TemporaryFolder();
        var zip = CreatePackage(work.Path);
        var published = new string('c', 64);
        using var http = new HttpClient(Serve(zip, $"{published} *{PackageName}"));
        var client = new AppUpdateClient(http, TestAgent.Value);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.DownloadAsync(Release(zip.Length, null), Path.Combine(work.Path, "updates"), null, CancellationToken.None));
        // The release API and the checksum file must agree.
        var actual = Convert.ToHexStringLower(SHA256.HashData(zip));
        using var mismatch = new HttpClient(Serve(zip, $"{actual} *{PackageName}"));
        await Assert.ThrowsAsync<InvalidDataException>(() => new AppUpdateClient(mismatch, TestAgent.Value)
            .DownloadAsync(Release(zip.Length, published), Path.Combine(work.Path, "updates"), null, CancellationToken.None));
    }

    [Fact]
    public void ArchiveEntriesOutsideTheFolderAreRejected()
    {
        using var work = new TemporaryFolder();
        var zip = Path.Combine(work.Path, "unsafe.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(archive.CreateEntry("..\\outside.txt").Open())) writer.Write("x");
        Assert.Throws<InvalidDataException>(() => AppUpdateClient.Extract(zip, Path.Combine(work.Path, "package"), CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(work.Path, "outside.txt")));
    }

    [Fact]
    public void InstallingReplacesPackageFilesAndKeepsWhatTheUserAdded()
    {
        using var work = new TemporaryFolder();
        var target = Installation(Path.Combine(work.Path, "app"), "old");
        Write(target, "tools/ffmpeg.exe", "user ffmpeg");
        Write(target, "Language/fr.json", "user language");
        Write(target, "logs/desktop.log", "log");
        Write(target, "runtime/shared/10.0.15/coreclr.dll", "old runtime");
        Write(target, "Retired.dll", "old");
        Write(target, "NotInManifest.txt", "kept");
        Write(target, UpdateInstaller.ManifestName, "CD Info Works.exe\nCDInfoWorks.Desktop.dll\nRetired.dll\nLanguage/ja.json\n../escape.txt\n");
        Write(work.Path, "escape.txt", "outside");
        var package = Installation(Path.Combine(work.Path, "package"), "new");
        Write(package, "runtime/shared/10.0.16/coreclr.dll", "new runtime");
        Write(package, "Language/ja.json", "new ja");
        Write(package, UpdateInstaller.ManifestName, "new manifest");

        UpdateInstaller.Apply(package, target);

        Assert.Equal("new", Read(target, AppUpdateClient.ExecutableName));
        Assert.Equal("new", Read(target, "CDInfoWorks.Desktop.dll"));
        Assert.Equal("new ja", Read(target, "Language/ja.json"));
        Assert.Equal("new runtime", Read(target, "runtime/shared/10.0.16/coreclr.dll"));
        Assert.Equal("new manifest", Read(target, UpdateInstaller.ManifestName));
        Assert.False(File.Exists(Path.Combine(target, "runtime/shared/10.0.15/coreclr.dll")));
        Assert.False(File.Exists(Path.Combine(target, "Retired.dll")));
        Assert.Equal("user ffmpeg", Read(target, "tools/ffmpeg.exe"));
        Assert.Equal("user language", Read(target, "Language/fr.json"));
        Assert.Equal("log", Read(target, "logs/desktop.log"));
        Assert.Equal("kept", Read(target, "NotInManifest.txt"));
        Assert.Equal("outside", Read(work.Path, "escape.txt"));
        Assert.False(Directory.Exists(Path.Combine(target, ".update-backup")));
    }

    [Fact]
    public void AFailedInstallRestoresThePreviousVersion()
    {
        if (!OperatingSystem.IsWindows()) return; // The app installs its own updates, and open files block it, only on Windows.
        using var work = new TemporaryFolder();
        var target = Installation(Path.Combine(work.Path, "app"), "old");
        Write(target, "runtime/host/old.dll", "old runtime");
        Write(target, "zz-locked.dll", "old locked");
        var package = Installation(Path.Combine(work.Path, "package"), "new");
        Write(package, "added.dll", "new");
        Write(package, "zz-locked.dll", "new locked");

        using (new FileStream(Path.Combine(target, "zz-locked.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => UpdateInstaller.Apply(package, target));

        Assert.Equal("old", Read(target, AppUpdateClient.ExecutableName));
        Assert.Equal("old", Read(target, "CDInfoWorks.Desktop.dll"));
        Assert.Equal("old runtime", Read(target, "runtime/host/old.dll"));
        Assert.Equal("old locked", Read(target, "zz-locked.dll"));
        Assert.False(File.Exists(Path.Combine(target, "added.dll")));
    }

    [Fact]
    public void OnlyACdInfoWorksFolderIsReplaced()
    {
        using var work = new TemporaryFolder();
        var package = Installation(Path.Combine(work.Path, "package"), "new");
        var other = Path.Combine(work.Path, "other");
        Write(other, "file.txt", "unrelated");
        Assert.Throws<InvalidOperationException>(() => UpdateInstaller.Apply(package, other));
        Assert.Throws<InvalidOperationException>(() => UpdateInstaller.Apply(package, package));
        Assert.Equal("unrelated", Read(other, "file.txt"));
        Assert.True(UpdateInstaller.CanWrite(work.Path));
    }

    [Fact]
    public void UpdatePreferencesAreKeptWhenSettingsAreSaved()
    {
        using var work = new TemporaryFolder();
        var store = new DesktopSettingsStore(Path.Combine(work.Path, "settings.json"));
        Assert.True(store.Load().CheckForUpdates);
        Assert.True(store.Load().AutoLookupCdInfoMaster);
        Assert.True(new MainWindowViewModel().AutoLookupCdInfoMaster);
        var checkedAt = new DateTimeOffset(2026, 12, 11, 3, 0, 0, TimeSpan.Zero);
        store.Save(new DesktopSettings { OutputDirectory = work.Path, LastUpdateCheck = checkedAt, SkippedUpdateVersion = "1.1.0" });
        var model = new MainWindowViewModel();
        model.ApplySettings(store.Load());
        var settings = new SettingsViewModel(model, store) { CheckForUpdates = false };
        Assert.True(settings.TrySave());
        var saved = store.Load();
        Assert.False(saved.CheckForUpdates);
        Assert.Equal(checkedAt, saved.LastUpdateCheck);
        Assert.Equal("1.1.0", saved.SkippedUpdateVersion);
        Assert.False(model.CheckForUpdates);
    }

    private static LatestRelease Release(long size, string? digest) => new(AppVersion, "v" + AppVersion.ToString(3),
        new Uri("https://github.com/sake-mikan/cd-info-works/releases/latest"), "", null,
        new(PackageName, new Uri(Download + PackageName), size, digest),
        new(PackageName + ".sha256", new Uri(Download + PackageName + ".sha256"), 97, null));

    private static StubHttp Serve(byte[] zip, string checksum) => new(request =>
    {
        var path = request.RequestUri!.AbsolutePath;
        var content = path.EndsWith(".sha256", StringComparison.Ordinal) ? Encoding.ASCII.GetBytes(checksum) :
            path.EndsWith(".zip", StringComparison.Ordinal) ? zip : null;
        return content is null ? new(HttpStatusCode.NotFound) { RequestMessage = request } :
            new(HttpStatusCode.OK) { Content = new ByteArrayContent(content), RequestMessage = request };
    });

    /// <summary>A release ZIP whose executable carries file version 1.0.0, like the published package.</summary>
    private static byte[] CreatePackage(string work)
    {
        var folder = Path.Combine(work, "source");
        Directory.CreateDirectory(Path.Combine(folder, "Language"));
        File.Copy(typeof(MainWindowViewModel).Assembly.Location, Path.Combine(folder, AppUpdateClient.ExecutableName));
        File.WriteAllText(Path.Combine(folder, "Language", "ja.json"), "ja");
        var zip = Path.Combine(work, "package.zip");
        ZipFile.CreateFromDirectory(folder, zip);
        return File.ReadAllBytes(zip);
    }

    private static string Installation(string folder, string content)
    {
        Write(folder, AppUpdateClient.ExecutableName, content);
        Write(folder, "CDInfoWorks.Desktop.dll", content);
        return folder;
    }

    private static void Write(string root, string relative, string content)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string Read(string root, string relative) => File.ReadAllText(Path.Combine(root, relative));

    private sealed class SyncProgress(Action<UpdateProgress> report) : IProgress<UpdateProgress>
    {
        public void Report(UpdateProgress value) => report(value);
    }

    private sealed class TemporaryFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("cdinfoworks-update-").FullName;
        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task UpdateWaitsForAShortLookupButNotForALongRip()
    {
        var checks = 0;
        Assert.True(await Desktop.Updates.UpdateCoordinator.BecomesTrueAsync(() => ++checks > 2, TimeSpan.FromSeconds(20), CancellationToken.None));
        Assert.False(await Desktop.Updates.UpdateCoordinator.BecomesTrueAsync(() => false, TimeSpan.FromMilliseconds(300), CancellationToken.None));
    }
}
