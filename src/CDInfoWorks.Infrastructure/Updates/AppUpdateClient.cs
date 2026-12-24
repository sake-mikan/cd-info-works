using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CDInfoWorks.Infrastructure.Networking;

namespace CDInfoWorks.Infrastructure.Updates;

public sealed record ReleaseAsset(string Name, Uri Url, long Size, string? Sha256);

/// <summary>The newest published release. Package is null when the release has no ZIP for this build.</summary>
public sealed record LatestRelease(Version Version, string Tag, Uri Page, string Notes, DateTimeOffset? PublishedAt,
    ReleaseAsset? Package, ReleaseAsset? Checksum)
{
    public bool CanInstall => Package is not null && Checksum is not null;
}

/// <summary>A verified release ZIP and the folder it was extracted to.</summary>
/// <param name="PackageDirectory">The extracted ZIP; for a setup, the folder that holds it.</param>
public sealed record DownloadedUpdate(Version Version, string ArchivePath, string PackageDirectory)
{
    public bool IsSetup => ArchivePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
}

public enum UpdateStage { Downloading, Verifying, Extracting }

public readonly record struct UpdateProgress(UpdateStage Stage, long DownloadedBytes = 0, long? ContentLength = null);

/// <summary>Finds the latest GitHub release and downloads its Windows ZIP after checking the published SHA-256.</summary>
public sealed partial class AppUpdateClient(HttpClient http, string userAgent, Uri? latestReleaseApi = null)
{
    public static readonly Uri DefaultLatestReleaseApi = new("https://api.github.com/repos/sake-mikan/cd-info-works/releases/latest");
    public const string ExecutableName = "CD Info Works.exe";
    private const int MaximumReleaseJson = 1024 * 1024;
    private const int MaximumChecksumFile = 4096;
    private const long MaximumPackageBytes = 512L * 1024 * 1024;
    private const long MaximumExtractedBytes = 1024L * 1024 * 1024;
    private readonly Uri api = latestReleaseApi ?? DefaultLatestReleaseApi;

    public static string PackageName(Version version, bool localVerification, bool setup = false) =>
        $"CDInfoWorks-{version.ToString(3)}-win-x64{(localVerification ? "-no-accuraterip" : "")}{(setup ? "-setup.exe" : ".zip")}";

    /// <returns>The latest release, or null when the repository has no published release yet.</returns>
    /// <param name="setup">The app was installed by the setup: prefer the setup asset, and fall back to the ZIP.</param>
    public async Task<LatestRelease?> GetLatestAsync(bool localVerification, CancellationToken token, bool setup = false)
    {
        using var request = ApplicationUserAgent.Get(api, userAgent);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var json = await BoundedResponse.ReadAsync(response.Content, MaximumReleaseJson, token).ConfigureAwait(false);
        return ParseRelease(json, localVerification, api, setup);
    }

    internal static LatestRelease? ParseRelease(ReadOnlySpan<byte> json, bool localVerification, Uri api, bool setup = false)
    {
        var release = ParseRelease(json, localVerification, api, PackageNameFor(setup));
        return setup && release is { CanInstall: false } ? ParseRelease(json, localVerification, api, PackageNameFor(false)) : release;
        Func<Version, string> PackageNameFor(bool asSetup) => version => PackageName(version, localVerification, asSetup);
    }

    private static LatestRelease? ParseRelease(ReadOnlySpan<byte> json, bool localVerification, Uri api, Func<Version, string> packageNameFor)
    {
        using var document = JsonDocument.Parse(json.ToArray());
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || Bool(root, "draft") || Bool(root, "prerelease")) return null;
        var tag = String(root, "tag_name");
        var match = tag is null ? null : TagPattern().Match(tag);
        if (match is not { Success: true }) return null;
        var version = new Version(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture));
        var page = TrustedUri(String(root, "html_url"), api) ?? throw new InvalidDataException("Unexpected release page.");
        DateTimeOffset? published = DateTimeOffset.TryParse(String(root, "published_at"), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var date) ? date : null;
        var packageName = packageNameFor(version);
        ReleaseAsset? package = null, checksum = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = String(asset, "name");
                if (name != packageName && name != packageName + ".sha256") continue;
                var url = TrustedUri(String(asset, "browser_download_url"), api);
                var size = asset.TryGetProperty("size", out var value) && value.TryGetInt64(out var bytes) ? bytes : 0;
                if (url is null || size <= 0) continue;
                var digest = String(asset, "digest");
                var sha = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) &&
                    IsSha256(digest[7..]) ? digest[7..].ToLowerInvariant() : null;
                if (name == packageName) package = new(name, url, size, sha);
                else checksum = new(name!, url, size, sha);
            }
        }
        var notes = String(root, "body") ?? "";
        return new(version, tag!, page, notes.Length > 20_000 ? notes[..20_000] : notes, published, package, checksum);
    }

    /// <summary>Downloads the release ZIP into <paramref name="workDirectory"/>, checks its SHA-256 and extracts it.</summary>
    public async Task<DownloadedUpdate> DownloadAsync(LatestRelease release, string workDirectory,
        IProgress<UpdateProgress>? progress, CancellationToken token)
    {
        if (release.Package is not { } package || release.Checksum is not { } checksum)
            throw new InvalidDataException("The release has no package for this build.");
        if (package.Size > MaximumPackageBytes) throw new InvalidDataException("The update package is too large.");
        var folder = Path.Combine(workDirectory, release.Version.ToString(3));
        DeleteDirectory(folder);
        Directory.CreateDirectory(folder);

        var expected = await ReadChecksumAsync(checksum, package.Name, token).ConfigureAwait(false);
        if (package.Sha256 is { } published && published != expected)
            throw new InvalidDataException("The published checksums do not agree.");
        var archive = Path.Combine(folder, package.Name);
        await DownloadPackageAsync(package, archive, expected, progress, token).ConfigureAwait(false);
        if (package.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            if (ReadFileVersion(archive)?.ToString(3) != release.Version.ToString(3))
                throw new InvalidDataException("The setup is not the expected version.");
            return new(release.Version, archive, folder);
        }

        progress?.Report(new(UpdateStage.Extracting));
        var extracted = Path.Combine(folder, "package");
        await Task.Run(() => Extract(archive, extracted, token), token).ConfigureAwait(false);
        var executable = Path.Combine(extracted, ExecutableName);
        if (!File.Exists(executable) || ReadFileVersion(executable) is not { } fileVersion ||
            fileVersion.ToString(3) != release.Version.ToString(3))
            throw new InvalidDataException("The update package does not contain the expected version.");
        return new(release.Version, archive, extracted);
    }

    private async Task<string> ReadChecksumAsync(ReleaseAsset checksum, string packageName, CancellationToken token)
    {
        using var request = ApplicationUserAgent.Get(checksum.Url, userAgent);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        RequireTrustedFinalUri(response);
        var bytes = await BoundedResponse.ReadAsync(response.Content, MaximumChecksumFile, token).ConfigureAwait(false);
        if (checksum.Sha256 is { } digest && Convert.ToHexStringLower(SHA256.HashData(bytes)) != digest)
            throw new InvalidDataException("The checksum file does not match its published digest.");
        return ParseChecksum(Encoding.ASCII.GetString(bytes), packageName) ??
            throw new InvalidDataException("The checksum file does not name the update package.");
    }

    internal static string? ParseChecksum(string text, string packageName)
    {
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && IsSha256(parts[0]) && parts[1].TrimStart('*') == packageName)
                return parts[0].ToLowerInvariant();
        }
        return null;
    }

    private async Task DownloadPackageAsync(ReleaseAsset package, string path, string expectedSha256,
        IProgress<UpdateProgress>? progress, CancellationToken token)
    {
        using var request = ApplicationUserAgent.Get(package.Url, userAgent);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        RequireTrustedFinalUri(response);
        var length = response.Content.Headers.ContentLength ?? package.Size;
        if (length != package.Size) throw new InvalidDataException("Unexpected update package size.");
        progress?.Report(new(UpdateStage.Downloading, 0, length));
        await using (var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
        await using (var destination = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, true))
        {
            var buffer = new byte[81920];
            long total = 0;
            var lastReport = Environment.TickCount64;
            int read;
            while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
            {
                total += read;
                if (total > package.Size) throw new InvalidDataException("The update package is larger than published.");
                await destination.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                if (progress is not null && Environment.TickCount64 - lastReport >= 100)
                {
                    lastReport = Environment.TickCount64;
                    progress.Report(new(UpdateStage.Downloading, total, length));
                }
            }
            progress?.Report(new(UpdateStage.Downloading, total, length));
            if (total != package.Size) throw new InvalidDataException("The update package download is incomplete.");
            progress?.Report(new(UpdateStage.Verifying));
            destination.Position = 0;
            var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(destination, token).ConfigureAwait(false));
            if (hash != expectedSha256) throw new InvalidDataException("The update package checksum does not match.");
        }
    }

    /// <summary>Extracts every file under <paramref name="destination"/>. Entries that point outside it are rejected.</summary>
    internal static void Extract(string archivePath, string destination, CancellationToken token)
    {
        DeleteDirectory(destination);
        var root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);
        using var archive = ZipFile.OpenRead(archivePath);
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/')) continue;
            var target = Path.GetFullPath(Path.Combine(root, name));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) || name.Split('/').Contains(".."))
                throw new InvalidDataException("The update package contains an unsafe path.");
            total += entry.Length;
            if (total > MaximumExtractedBytes) throw new InvalidDataException("The update package is too large.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: false);
        }
    }

    private static Version? ReadFileVersion(string path)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        return info.FileMajorPart == 0 && info.FileMinorPart == 0 && info.FileBuildPart == 0 ? null :
            new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
    }

    internal static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }

    private void RequireTrustedFinalUri(HttpResponseMessage response)
    {
        var final = response.RequestMessage?.RequestUri;
        if (final is null || (final.Scheme != Uri.UriSchemeHttps && !final.IsLoopback))
            throw new InvalidDataException("The update was not served over HTTPS.");
    }

    /// <summary>Release links must point to GitHub, or to the same local host when a test server replaces the API.</summary>
    private static Uri? TrustedUri(string? value, Uri api)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme == Uri.UriSchemeHttps && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)) return uri;
        return api.IsLoopback && uri.IsLoopback && uri.Port == api.Port ? uri : null;
    }

    private static bool IsSha256(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit);
    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    [GeneratedRegex(@"^v?(\d{1,4})\.(\d{1,4})\.(\d{1,4})$")]
    private static partial Regex TagPattern();
}
