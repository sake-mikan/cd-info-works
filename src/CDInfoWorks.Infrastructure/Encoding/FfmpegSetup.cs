using System.IO.Compression;
using System.Security.Cryptography;

namespace CDInfoWorks.Infrastructure.Exporting;

public enum FfmpegSetupStage { Downloading, Verifying, Installing }

public readonly record struct FfmpegSetupProgress(FfmpegSetupStage Stage, long DownloadedBytes = 0, long? ContentLength = null);

public sealed class FfmpegSetup(HttpClient http, string appTools, string userCache, string? legacyUserCache = null)
{
    // installer/CDInfoWorks.iss downloads the same archive; a test keeps the two in step.
    internal const string Build = "ffmpeg-9.0.2-essentials_build";
    internal const string ArchiveHash = "60f467265b1e312373dbcd92200c2618a74850f98d3d078e94296bb3fa2047ba";
    internal const string PackageUrl = "https://github.com/GyanD/codexffmpeg/releases/download/9.0.2/" + Build + ".zip";
    private const long MaximumBytes = 192L * 1024 * 1024;
    // The archive is pinned by its SHA-256, so its size is known before asking the user to download it.
    public const string Version = "9.0.2 essentials";
    public const long DownloadBytes = 114_768_076;
    public const long InstalledBytes = 105_423_872;
    private readonly SemaphoreSlim gate = new(1);
    private readonly string? legacyPath = legacyUserCache is null ? null : Path.Combine(legacyUserCache, Build, "ffmpeg.exe");
    public string GetPath(bool useLocalAppData) =>
        Path.Combine(useLocalAppData ? Path.Combine(userCache, Build) : appTools, "ffmpeg.exe");
    internal string? LegacyInstalledPath => File.Exists(legacyPath) ? legacyPath : null;

    private IEnumerable<string> LocalAppDataPaths()
    {
        var current = GetPath(useLocalAppData: true);
        yield return current;
        if (legacyPath is not null && !string.Equals(legacyPath, current, StringComparison.OrdinalIgnoreCase))
            yield return legacyPath;
    }

    public IReadOnlyList<string> FindLocalAppDataExecutables() => LocalAppDataPaths().Where(File.Exists).ToArray();

    public async Task<bool> RemoveLocalAppDataExecutablesAsync(IReadOnlyList<string> confirmedPaths)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var removed = true;
            foreach (var path in LocalAppDataPaths().Where(confirmedPaths.Contains))
            {
                try
                {
                    if (IsRegularCacheFile(path)) File.Delete(path);
                    else removed = false;
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { removed = false; }
            }
            return removed;
        }
        finally { gate.Release(); }
    }

    private static bool IsRegularCacheFile(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return false;
        for (var directory = Directory.GetParent(path); directory is not null; directory = directory.Parent)
        {
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        }
        return true;
    }

    public Task<string> EnsureAsync(bool useLocalAppData, CancellationToken token) => EnsureAsync(useLocalAppData, token, null);

    public async Task<string> EnsureAsync(bool useLocalAppData, CancellationToken token, IProgress<FfmpegSetupProgress>? progress)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var target = GetPath(useLocalAppData);
            if (File.Exists(target)) return target;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(5));
            var cancellation = deadline.Token;
            var destination = Path.GetDirectoryName(target)!;
            var working = Path.Combine(destination, ".ffmpeg-" + Guid.NewGuid().ToString("N") + ".partial");
            Directory.CreateDirectory(working);
            try
            {
                var zip = Path.Combine(working, "download.zip");
                await DownloadAsync(zip, cancellation, progress).ConfigureAwait(false);
                progress?.Report(new(FfmpegSetupStage.Installing));
                using (var archive = ZipFile.OpenRead(zip))
                {
                    await ExtractAsync(archive, Build + "/bin/ffmpeg.exe", Path.Combine(working, "ffmpeg.exe"), cancellation)
                        .ConfigureAwait(false);
                    var licenseName = archive.GetEntry(Build + "/LICENSE") is null ? "LICENSE.txt" : "LICENSE";
                    await ExtractAsync(archive, Build + "/" + licenseName, Path.Combine(working, "LICENSE.txt"), cancellation)
                        .ConfigureAwait(false);
                }
                File.Delete(zip);
                cancellation.ThrowIfCancellationRequested();
                // The tools folder can already contain other executables. Publish FFmpeg last so
                // discovery never observes a partial copy or an installation missing its license.
                var license = Path.Combine(destination, useLocalAppData ? "LICENSE.txt" : "ffmpeg.LICENSE.txt");
                PublishIfAbsent(Path.Combine(working, "LICENSE.txt"), license);
                PublishIfAbsent(Path.Combine(working, "ffmpeg.exe"), target);
                return target;
            }
            finally
            {
                try { Directory.Delete(working, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (!token.IsCancellationRequested &&
            ex is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException or InvalidDataException)
        { throw new AlbumExportException(ExportError.FfmpegDownloadFailed); }
        finally { gate.Release(); }
    }

    private static void PublishIfAbsent(string source, string target)
    {
        try { File.Move(source, target); }
        catch (IOException) when (File.Exists(target)) { }
    }

    private async Task DownloadAsync(string path, CancellationToken token, IProgress<FfmpegSetupProgress>? progress)
    {
        using var response = await http.GetAsync(PackageUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var contentLength = response.Content.Headers.ContentLength;
        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps || contentLength > MaximumBytes)
            throw new InvalidDataException("Unexpected FFmpeg package.");
        progress?.Report(new(FfmpegSetupStage.Downloading, 0, contentLength));
        await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var destination = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, true);
        var buffer = new byte[81920];
        int read;
        long total = 0;
        var lastReport = Environment.TickCount64;
        while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            total += read;
            if (total > MaximumBytes) throw new InvalidDataException("FFmpeg package is too large.");
            await destination.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            if (progress is not null && Environment.TickCount64 - lastReport >= 100)
            {
                lastReport = Environment.TickCount64;
                progress.Report(new(FfmpegSetupStage.Downloading, total, contentLength));
            }
        }
        progress?.Report(new(FfmpegSetupStage.Downloading, total, contentLength));
        progress?.Report(new(FfmpegSetupStage.Verifying));
        destination.Position = 0;
        var sha256 = await SHA256.HashDataAsync(destination, token).ConfigureAwait(false);
        if (!sha256.AsSpan().SequenceEqual(Convert.FromHexString(ArchiveHash)))
            throw new InvalidDataException("FFmpeg download checksum does not match.");
    }

    private static async Task ExtractAsync(ZipArchive archive, string name, string destination, CancellationToken token)
    {
        var entry = archive.GetEntry(name);
        if (entry is null || entry.Length is <= 0 or > MaximumBytes)
            throw new InvalidDataException("FFmpeg archive is missing a required file.");
        await using var input = entry.Open();
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        await input.CopyToAsync(output, token).ConfigureAwait(false);
    }
}
