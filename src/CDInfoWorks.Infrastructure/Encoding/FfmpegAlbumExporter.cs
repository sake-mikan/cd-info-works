using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using CDInfoWorks.Domain.Encoding;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Domain.Ripping;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Ripping;

namespace CDInfoWorks.Infrastructure.Exporting;

public record AlbumExportOptions(ConfirmedMetadata? Metadata, AudioFormat Format, string Folder,
    IReadOnlyDictionary<int, string> FileNames, string? FfmpegPath, bool IncludeCover)
{
    public string AlbumTemplate { get; init; } = ExportNaming.DefaultFolder;
    public FrontCover? ChosenCover { get; init; }
    public AudioEncodingOptions Encoding { get; init; } = AudioEncodingOptions.Default;
    public DiscToc? SourceToc { get; init; }
    public bool AutoVerify { get; init; }
    public bool SaveAlbumLogs { get; init; }
    public string? LamePath { get; init; }
    public bool JapaneseGenres { get; init; } = true;
    public bool UseLocalAppDataForFfmpeg { get; init; }
    public bool UseFullWidthFileNameCharacters { get; init; }
    /// <summary>Gets FFmpeg when none is installed, after asking the user. Without it, FFmpeg is downloaded without asking.</summary>
    public Func<bool, CancellationToken, Task<string>>? ProvideFfmpeg { get; init; }
}

public sealed record AlbumExportRequest(RipResult Rip, ConfirmedMetadata? Metadata, AudioFormat Format, string Folder,
    IReadOnlyDictionary<int, string> FileNames, string? FfmpegPath, bool IncludeCover)
    : AlbumExportOptions(Metadata, Format, Folder, FileNames, FfmpegPath, IncludeCover);

public sealed record AlbumExportResult(string Folder, bool CoverEmbedded, bool CoverUnavailable)
{
    public string? QualityLogPath { get; init; }
    public bool NumberedFolder { get; init; }
    public ImmutableArray<IndependentTrackResult> IndependentResults { get; init; } = [];
    /// <summary>Tag fields that could not be stored as selected. The audio was saved; each file keeps the value written while encoding, if any.</summary>
    public ImmutableArray<ExportTagWarning> TagWarnings { get; init; } = [];
}
public sealed record ExportTagWarning(int TrackNumber, string Field);
public sealed record DirectAlbumExportResult(AlbumExportResult Export, IReadOnlyList<AccurateRipTrackResult> Checksums);
public enum ExportError { EncoderMissing, CodecUnavailable, InvalidFilename, EncodeFailed, InvalidTemplate, InvalidFolder, InvalidEncoding, ExternalLame, FfmpegDownloadFailed, WmaLosslessUnavailable, PathTooLong, FfmpegDownloadDeclined }
public sealed class AlbumExportException(ExportError error, Exception? inner = null) : IOException(error.ToString(), inner) { public ExportError Error { get; } = error; }

public sealed partial class FfmpegAlbumExporter(CoverArtArchive artwork, FfmpegSetup? setup = null,
    Func<string, Action<Stream>, CancellationToken, Task>? windowsLosslessEncoder = null)
{
    public string? AutomaticEncoder(bool useLocalAppData)
    {
        if (setup is null) return FindEncoder(null);
        var preferred = setup.GetPath(useLocalAppData);
        if (File.Exists(preferred)) return preferred;
        var alternate = setup.GetPath(!useLocalAppData);
        return FindEncoder(null) ?? (File.Exists(alternate) ? alternate : setup.LegacyInstalledPath);
    }

    public string? FfmpegDownloadPath(bool useLocalAppData) => setup?.GetPath(useLocalAppData);

    private async Task<string> GetEncoderAsync(AlbumExportOptions request, CancellationToken token)
    {
        var path = string.IsNullOrWhiteSpace(request.FfmpegPath)
            ? AutomaticEncoder(request.UseLocalAppDataForFfmpeg) : FindEncoder(request.FfmpegPath);
        return path ?? (setup is null ? throw new AlbumExportException(ExportError.EncoderMissing) :
            request.ProvideFfmpeg is { } provide ? await provide(request.UseLocalAppDataForFfmpeg, token).ConfigureAwait(false) :
            await setup.EnsureAsync(request.UseLocalAppDataForFfmpeg, token).ConfigureAwait(false));
    }

    public Task<AlbumExportResult> ExportAsync(AlbumExportRequest request, CancellationToken token) =>
        ExportAsync(request, request.Rip, token);

    public Task<AlbumExportResult> ExportAsync(AlbumExportOptions request, RipResult rip, CancellationToken token)
        => ExportAsync(request, rip, token, null);

    public Task<AlbumExportResult> ExportAsync(AlbumExportOptions request, RipResult rip, CancellationToken token, IProgress<RipProgress>? progress)
    {
        if (rip.Status != RipStatus.Completed || rip.Tracks.IsDefaultOrEmpty)
            throw new AlbumExportException(ExportError.InvalidFilename);
        var report = new RipQualityReport(request.Format.ToString(), request.SourceToc, rip.DriveName,
            rip.ReadSettings, false, request.AutoVerify, fromSavedWav: true) { PreviousIndependentResults = rip.IndependentResults };
        return ExportWithReportAsync(request, rip.Tracks.Select(track => track.TrackNumber).ToArray(), async encode =>
        {
            foreach (var track in rip.Tracks)
            {
                token.ThrowIfCancellationRequested();
                var sectors = track.Samples / CdWave.FramesPerSector;
                progress?.Report(new(track.TrackNumber, 0, sectors) { Stage = RipProgressStage.Encoding });
                // Keep a read handle open while FFmpeg consumes the validated source.
                report.Stage = "validate-source-wav";
                using var input = CdWave.OpenChecked(track, checked((int)track.Samples), token);
                report.AddTrack(false, track);
                report.Stage = "encode";
                await encode(track.TrackNumber, track.PcmPath, null, token).ConfigureAwait(false);
                progress?.Report(new(track.TrackNumber, sectors, sectors) { Stage = RipProgressStage.Encoding, TrackComplete = true });
            }
            report.CopyReadCompleted = true;
        }, report, progress, token);
    }

    public async Task<DirectAlbumExportResult> ExportDirectAsync(AlbumExportOptions request, RepeatedReadRipper ripper,
        RipRequest disc, IProgress<RipProgress>? progress, CancellationToken token)
    {
        IReadOnlyList<AccurateRipTrackResult> checksums = [];
        var report = new RipQualityReport(request.Format.ToString(), disc);
        var export = await ExportWithReportAsync(request, disc.TrackNumbers, async encode =>
        {
            checksums = await ripper.ReadPcmAsync(disc, (number, write, ct) => encode(number, null, write, ct), progress, report, token)
                .ConfigureAwait(false);
        }, report, progress, token).ConfigureAwait(false);
        return new(export, checksums);
    }

    private async Task<AlbumExportResult> ExportWithReportAsync(AlbumExportOptions request, IReadOnlyList<int> tracks,
        Func<Func<int, string?, Action<Stream>?, CancellationToken, Task>, Task> encodeTracks, RipQualityReport report,
        IProgress<RipProgress>? progress, CancellationToken token)
    {
        try { return await ExportCoreAsync(request, tracks, encodeTracks, report, progress, token).ConfigureAwait(false); }
        catch (Exception ex)
        {
            report.WriteFailure(request.Folder, ex, token, ex is AlbumExportException export ? export.Error.ToString() : null);
            throw;
        }
    }

    private async Task<AlbumExportResult> ExportCoreAsync(AlbumExportOptions request, IReadOnlyList<int> tracks,
        Func<Func<int, string?, Action<Stream>?, CancellationToken, Task>, Task> encodeTracks, RipQualityReport report,
        IProgress<RipProgress>? progress, CancellationToken token)
    {
        if (!request.Encoding.IsValid()) throw new AlbumExportException(ExportError.InvalidEncoding);
        var (codec, extension, muxer) = Format(request.Format);
        var files = PlanNames(tracks, request.FileNames, extension, request.UseFullWidthFileNameCharacters);
        var release = request.Metadata is { } metadata ? MetadataComparison.UnambiguousMusicBrainzRelease(metadata.Candidates) : null;
        var needsNativeTags = request.Metadata is { } selectedMetadata && (selectedMetadata.Candidates.Any(candidate =>
            candidate.Source.ProviderId == MetadataProviderIds.MusicCenter) || selectedMetadata.Fields.Keys.Any(key => key.Field is
                MetadataField.AlbumSort or MetadataField.AlbumArtistSort or MetadataField.TitleSort or MetadataField.ArtistSort or MetadataField.ComposerSort));
        var relative = ExportNaming.AlbumPath(request.AlbumTemplate, null, request.Format, tracks.Count, request.Metadata?.Fields,
            request.JapaneseGenres, request.UseFullWidthFileNameCharacters);
        var root = Path.GetFullPath(request.Folder);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException();
        var staging = Path.Combine(root, $".CDInfoWorks-{Guid.NewGuid():N}.partial");
        ExportNaming.ValidateOutputLengths(root, relative, staging, files.Values, request.SaveAlbumLogs);
        report.Stage = "prepare-encoder";
        var useWindowsLossless = request.Format == AudioFormat.WmaLossless;
        var encodeLossless = useWindowsLossless ? windowsLosslessEncoder ??
            throw new AlbumExportException(ExportError.WmaLosslessUnavailable) : null;
        string? executable = null;
        var lame = request.Format == AudioFormat.LameMp3 ? ResolveExternalLame(request.LamePath) : null;
        var lameHost = string.Equals(Path.GetExtension(lame), ".dll", StringComparison.OrdinalIgnoreCase) ? ResolveLameHost(lame!) : null;
        if (useWindowsLossless)
        {
            report.EncoderSettings = "Windows Media Audio Lossless (44.1 kHz, 16-bit stereo; Windows Media Format)";
        }
        else
        {
            executable = await GetEncoderAsync(request, token).ConfigureAwait(false);
            var ffmpegVersion = await ReadFfmpegVersionAsync(executable, token).ConfigureAwait(false);
            if (lame is null)
            {
                report.EncoderVersion = ffmpegVersion;
                report.EncoderSettings = codec + " " + string.Join(" ", AudioOptions(request.Format, request.Encoding));
                var encoders = await RunAsync(executable, ["-hide_banner", "-encoders"], token).ConfigureAwait(false);
                if (!encoders.Split('\n').Any(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: >= 2 } columns &&
                    columns[0].StartsWith('A') && columns[1] == codec)) throw new AlbumExportException(ExportError.CodecUnavailable);
            }
            else
            {
                report.EncoderVersion = await LameVersionAsync(lame, lameHost, token).ConfigureAwait(false);
                report.EncoderSettings = (lameHost is null ? "lame.exe " : "lame_enc.dll ") + string.Join(" ", LameOptions(request.Encoding)) +
                    (ffmpegVersion is null ? "" : " | Tag muxer: " + ffmpegVersion);
            }
        }

        FrontCover? cover = request.IncludeCover ? request.ChosenCover : null;
        var coverId = request.IncludeCover && cover is null ? CoverArtArchive.ExactReleaseId(release) : null;
        if (coverId is Guid id)
        {
            try { cover = await artwork.GetFrontAsync(id, token).ConfigureAwait(false); }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
            { /* Audio export can still complete. */ }
        }

        Directory.CreateDirectory(staging);
        var temporaryFiles = new List<string>();
        var tagWarnings = ImmutableArray.CreateBuilder<ExportTagWarning>();
        var asf = request.Format is AudioFormat.Wma or AudioFormat.WmaLossless;
        var nativeTags = needsNativeTags || asf && (cover is not null || request.Metadata is not null) ? new AudioTagEditor() : null;
        try
        {
            string? image = null;
            if (cover is not null && !asf)
            {
                image = Path.Combine(staging, ".cover" + cover.Extension);
                temporaryFiles.Add(image);
                await File.WriteAllBytesAsync(image, cover.Bytes, token).ConfigureAwait(false);
            }
            await encodeTracks(async (number, source, pcm, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                var target = Path.Combine(staging, files[number]);
                temporaryFiles.Add(target);
                if (encodeLossless is not null)
                {
                    var copy = pcm ?? (stream => CopyWavePcm(source!, stream, ct));
                    try { await encodeLossless(target, copy, ct).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException or InvalidCastException or NotSupportedException)
                    { throw new AlbumExportException(ExportError.WmaLosslessUnavailable, ex); }
                }
                else if (lame is null)
                {
                    var args = BuildArguments(request, number, tracks.Count, source, target, image, codec, muxer);
                    await RunAsync(executable!, args, ct, pcm).ConfigureAwait(false);
                }
                else
                {
                    var rawName = $".{Guid.NewGuid():N}.mp3";
                    var rawMp3 = Path.Combine(staging, rawName);
                    temporaryFiles.Add(rawMp3);
                    var copy = pcm ?? (stream => CopyWavePcm(source!, stream, ct));
                    await RunLameAsync(lame, lameHost, staging, rawName, request.Encoding, copy, ct).ConfigureAwait(false);
                    progress?.Report(new(number, 0, 0) { Stage = RipProgressStage.WritingTags });
                    var args = BuildArguments(request, number, tracks.Count, rawMp3, target, image, "copy", muxer, report.EncoderVersion);
                    await RunAsync(executable!, args, ct).ConfigureAwait(false);
                    File.Delete(rawMp3);
                }
                if (new FileInfo(target).Length <= 0) throw new AlbumExportException(ExportError.EncodeFailed);
                if (nativeTags is not null)
                {
                    ct.ThrowIfCancellationRequested();
                    report.Stage = "write-tags";
                    progress?.Report(new(number, 0, 0) { Stage = RipProgressStage.WritingTags });
                    var snapshot = nativeTags.Read(target);
                    var tags = BuildTags(request.Metadata?.Fields, request.Metadata?.Candidates ?? [], number, tracks.Count, request.JapaneseGenres);
                    var nativeCover = asf && cover is not null ? new AudioTagImage(cover.Bytes, cover.Extension == ".png" ? "image/png" : "image/jpeg") : null;
                    var skipped = new List<AudioTagValueException>();
                    nativeTags.SaveSkippingRejected(snapshot,
                        new(AudioTagEditor.ProjectFields(snapshot, tags).ToArray(), nativeCover is not null, nativeCover), skipped);
                    foreach (var error in skipped)
                    {
                        report.AddTagWarning(number, error);
                        tagWarnings.Add(new(number, error.Field));
                    }
                    report.Stage = "encode";
                }
                report.AddOutput(number, target);
            }).ConfigureAwait(false);
            if (image is not null) File.Delete(image);
            token.ThrowIfCancellationRequested();
            progress?.Report(new(0, 0, 0) { Stage = RipProgressStage.Saving });
            if (request.SourceToc is { } sourceToc && tracks.SequenceEqual(sourceToc.Tracks.Select(track => track.Number)))
            {
                var map = Path.Combine(staging, AlbumDiscMap.FileName);
                temporaryFiles.Add(map);
                await using var manifest = new FileStream(map, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await new AlbumDiscMap(sourceToc, files).WriteAsync(manifest, token).ConfigureAwait(false);
            }
            if (request.SaveAlbumLogs)
            {
                report.Stage = "write-log";
                temporaryFiles.Add(Path.Combine(staging, RipQualityLog.FileName));
                report.WriteCompleted(staging);
            }
            token.ThrowIfCancellationRequested();
            report.Stage = "publish";
            var parent = ExportNaming.ResolveParent(root, relative);
            var final = ExportNaming.Publish(staging, parent, Path.GetFileName(relative));
            return new(final, cover is not null, coverId is not null && cover is null)
            {
                QualityLogPath = request.SaveAlbumLogs ? Path.Combine(final, RipQualityLog.FileName) : null,
                NumberedFolder = Path.GetFileName(final) != Path.GetFileName(relative),
                IndependentResults = report.IndependentResults,
                TagWarnings = tagWarnings.ToImmutable()
            };
        }
        catch
        {
            foreach (var file in temporaryFiles) TryCleanup(() => File.Delete(file));
            TryCleanup(() => Directory.Delete(staging));
            throw;
        }
    }

    public static (string Encoder, string Extension, string Muxer) Format(AudioFormat format) => format switch
    {
        AudioFormat.Flac => ("flac", ".flac", "flac"),
        AudioFormat.Alac => ("alac", ".m4a", "ipod"),
        AudioFormat.LameMp3 => ("libmp3lame", ".mp3", "mp3"),
        AudioFormat.Aac => ("aac", ".m4a", "ipod"),
        AudioFormat.Wav => ("pcm_s16le", ".wav", "wav"),
        AudioFormat.Wma => ("wmav2", ".wma", "asf"),
        AudioFormat.WmaLossless => ("wmalossless", ".wma", "asf"),
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    private static async Task<string?> ReadFfmpegVersionAsync(string executable, CancellationToken token)
    {
        var version = await RunAsync(executable, ["-version"], token).ConfigureAwait(false);
        var versionLine = version.Split('\n', 2)[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return versionLine is ["ffmpeg", "version", var identifier, ..] && identifier.Length <= 160 &&
            identifier.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '+') ? "FFmpeg " + identifier : null;
    }

    public static IReadOnlyDictionary<int, string> PlanNames(RipResult rip, IReadOnlyDictionary<int, string> names, string extension)
    {
        if (rip.Status != RipStatus.Completed || rip.Tracks.IsDefaultOrEmpty)
            throw new AlbumExportException(ExportError.InvalidFilename);
        return PlanNames(rip.Tracks.Select(track => track.TrackNumber).ToArray(), names, extension);
    }

    public static IReadOnlyDictionary<int, string> PlanNames(IReadOnlyList<int> tracks, IReadOnlyDictionary<int, string> names, string extension,
        bool useFullWidthCharacters = false)
    {
        if (tracks.Count == 0 || names.Count != tracks.Count)
            throw new AlbumExportException(ExportError.InvalidFilename);
        var plan = new Dictionary<int, string>();
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var track in tracks)
        {
            if (!names.TryGetValue(track, out var name)) throw new AlbumExportException(ExportError.InvalidFilename);
            if (useFullWidthCharacters) name = ExportNaming.ReplaceInvalidCharacters(name, useFullWidthCharacters: true).Trim();
            if (!ValidStem(name) || !unique.Add(name + extension) || !plan.TryAdd(track, name + extension))
                throw new AlbumExportException(ExportError.InvalidFilename);
        }
        return plan;
    }

    internal static bool InvalidCharacter(char c) => char.IsControl(c) || "<>:\"/\\|?*".Contains(c);
    internal static bool ValidStem(string name) => name.Length is > 0 and <= 120 && name == name.Trim() &&
        !name.EndsWith('.') && !name.Any(InvalidCharacter) &&
        !Regex.IsMatch(name, @"\A(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]|CONIN\$|CONOUT\$) *(?:\.|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string DefaultStem(int track, string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return FormattableString.Invariant($"Track{track:00}");
        var safe = new string(title.Select(c => InvalidCharacter(c) ? '_' : c).ToArray());
        var available = Math.Min(safe.Length, 110);
        if (available > 0 && char.IsHighSurrogate(safe[available - 1])) available--;
        return FormattableString.Invariant($"{track:00} - {safe[..available].Trim().TrimEnd('.')}").TrimEnd();
    }

    public static IReadOnlyList<string> BuildArguments(AlbumExportRequest request, TrackReadResult track, string output,
        string? cover, string codec, string muxer) =>
        BuildArguments(request, track.TrackNumber, request.Rip.Tracks.Length, track.PcmPath, output, cover, codec, muxer);

    private static IReadOnlyList<string> BuildArguments(AlbumExportOptions request, int track, int trackCount, string? source,
        string output, string? cover, string codec, string muxer, string? externalLameVersion = null)
    {
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-n" };
        if (request.Format == AudioFormat.Wma) cover = null;
        if (source is null)
            args.AddRange(["-protocol_whitelist", "pipe", "-f", "s16le", "-ar", "44100", "-ac", "2", "-i", "pipe:0"]);
        else
            args.AddRange(["-protocol_whitelist", "file", "-f", codec == "copy" ? "mp3" : "wav", "-i", Path.GetFullPath(source)]);
        if (cover is not null)
            args.AddRange(["-protocol_whitelist", "file", "-f", Path.GetExtension(cover) == ".png" ? "png_pipe" : "jpeg_pipe", "-i", Path.GetFullPath(cover)]);
        args.AddRange(["-map", "0:a:0", "-map_metadata", "-1", "-c:a", codec]);
        if (cover is not null)
            args.AddRange(["-map", "1:v:0", "-c:v", "copy", "-disposition:v:0", "attached_pic",
                "-metadata:s:v:0", "title=Front cover", "-metadata:s:v:0", "comment=Cover (front)"]);
        args.AddRange(codec == "copy" ? ["-id3v2_version", "3"] : AudioOptions(request.Format, request.Encoding));
        if (externalLameVersion is not null)
        {
            // Suppress the muxer's automatic encoder tag and set ID3 TSSE and Xing separately.
            var version = externalLameVersion[(externalLameVersion.LastIndexOf(' ') + 1)..];
            args.AddRange(["-fflags", "+bitexact", "-metadata", "TSSE=" + externalLameVersion,
                "-metadata:s:a:0", "encoder=LAME" + version]);
        }
        foreach (var (key, value) in BuildTags(request.Metadata?.Fields, request.Metadata?.Candidates ?? [], track, trackCount, request.JapaneseGenres))
            if (key is not ("albumsort" or "albumartistsort" or "titlesort" or "artistsort" or "composersort"))
                args.AddRange(["-metadata", $"{key}={value}"]);
        args.AddRange(["-f", muxer, Path.GetFullPath(output)]);
        return args;
    }

    private static IReadOnlyList<string> AudioOptions(AudioFormat format, AudioEncodingOptions encoding) => format switch
    {
        AudioFormat.LameMp3 when encoding.Mp3Vbr => ["-q:a", encoding.Mp3Quality.ToString(CultureInfo.InvariantCulture), "-id3v2_version", "3"],
        AudioFormat.LameMp3 => ["-b:a", FormattableString.Invariant($"{encoding.Mp3Bitrate}k"), "-id3v2_version", "3"],
        AudioFormat.Aac when encoding.AacVbr => ["-profile:a", "aac_low", "-q:a", encoding.AacQuality.ToString(CultureInfo.InvariantCulture)],
        AudioFormat.Aac => ["-profile:a", "aac_low", "-b:a", FormattableString.Invariant($"{encoding.AacBitrate}k")],
        AudioFormat.Flac => ["-compression_level", encoding.FlacCompression.ToString(CultureInfo.InvariantCulture)],
        AudioFormat.Wma => ["-b:a", FormattableString.Invariant($"{encoding.WmaBitrate}k")],
        _ => []
    };

    public static IReadOnlyDictionary<string, string> BuildTags(IReadOnlyDictionary<FieldKey, FieldSelection>? fields,
        IEnumerable<MetadataCandidate> candidates, int track, int count, bool japaneseGenres = true)
    {
        var values = new Dictionary<string, string> { ["track"] = FormattableString.Invariant($"{track}/{count}") };
        if (fields is null) return values;
        void Add(string key, string? value) { if (!string.IsNullOrWhiteSpace(value)) values[key] = value.Replace("\0", ""); }
        string? Get(MetadataField field, int? number = null) => fields.GetValueOrDefault(new(field, number))?.Value;
        Add("title", Get(MetadataField.TrackTitle, track));
        Add("album", Get(MetadataField.AlbumTitle));
        Add("album_artist", Get(MetadataField.AlbumArtist));
        Add("artist", Get(MetadataField.TrackArtist, track));
        var date = Get(MetadataField.ReleaseDate);
        var year = Get(MetadataField.ReleaseYear);
        Add("date", year is not null && MetadataComparison.Year(date) != year ? year : date ?? year);
        var genre = Get(MetadataField.TrackGenre, track) ?? Get(MetadataField.Genre);
        Add("genre", genre is null ? null : GenreNames.ForField(MetadataField.Genre, genre, japaneseGenres));
        Add("catalog_number", Get(MetadataField.CatalogNumber));
        Add("barcode", Get(MetadataField.Barcode));
        var candidate = MetadataComparison.UnambiguousMusicBrainzRelease(candidates);
        Add("MUSICBRAINZ_ALBUMID", candidate?.Source.RecordId);
        Add("disc", Get(MetadataField.DiscNumber));
        Add("label", Get(MetadataField.Label));
        Add("ISRC", Get(MetadataField.Isrc, track));
        Add("composer", Get(MetadataField.Composer, track));
        Add("lyricist", Get(MetadataField.Lyricist, track));
        Add("arranger", Get(MetadataField.Arranger, track));
        AddSort("albumsort", MetadataField.AlbumSort, MetadataField.AlbumTitle);
        AddSort("albumartistsort", MetadataField.AlbumArtistSort, MetadataField.AlbumArtist);
        AddSort("titlesort", MetadataField.TitleSort, MetadataField.TrackTitle, track);
        AddSort("artistsort", MetadataField.ArtistSort, MetadataField.TrackArtist, track);
        AddSort("composersort", MetadataField.ComposerSort, MetadataField.Composer, track);
        return values;

        void AddSort(string tag, MetadataField sort, MetadataField name, int? number = null)
        {
            if (!fields.TryGetValue(new(sort, number), out var selected)) return;
            if (selected.Origin == ValueOrigin.User) { Add(tag, selected.Value); return; }
            var original = candidates.FirstOrDefault(candidate => candidate.Id == selected.CandidateId)?.Fields.GetValueOrDefault(new(name, number));
            if (original is not null && Get(name, number) is { } applied &&
                MetadataComparison.Key(name, original, ignoreNameOrder: false, ignoreVoiceCredit: true) ==
                MetadataComparison.Key(name, applied, ignoreNameOrder: false, ignoreVoiceCredit: true))
                Add(tag, selected.Value); // A reading only fits the names in the order it was written for.
        }
    }

    /// <summary>PATH, and on macOS the Homebrew and MacPorts folders, which apps started from the Finder do not have in it.</summary>
    public static IEnumerable<string> SearchFolders()
    {
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return OperatingSystem.IsMacOS() ? [.. folders, "/opt/homebrew/bin", "/usr/local/bin", "/opt/local/bin"] : folders;
    }

    public static string? FindEncoder(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var path = configured.Trim();
            if (Path.IsPathFullyQualified(path) && File.Exists(path) &&
                string.Equals(Path.GetFileName(path), OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg", StringComparison.OrdinalIgnoreCase)) return path;
            throw new AlbumExportException(ExportError.EncoderMissing);
        }
        var name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        var bundled = Path.Combine(AppContext.BaseDirectory, "tools", name);
        if (File.Exists(bundled)) return bundled;
        foreach (var dir in SearchFolders())
        {
            var directory = dir.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(directory)) continue;
            var path = Path.Combine(directory, name);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    private static string? ResolveExternalLame(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var path = value.Trim();
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path) ||
            !new[] { "lame.exe", "lame_enc.dll" }.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
            throw new AlbumExportException(ExportError.ExternalLame);
        return path;
    }

    private static IReadOnlyList<string> LameOptions(AudioEncodingOptions settings) =>
        settings.Mp3Vbr ? ["-V", settings.Mp3Quality.ToString(CultureInfo.InvariantCulture)] :
            ["--cbr", "-b", settings.Mp3Bitrate.ToString(CultureInfo.InvariantCulture)];

    private static string ResolveLameHost(string library)
    {
        try
        {
            using var stream = File.OpenRead(library);
            using var pe = new PEReader(stream);
            var architecture = pe.PEHeaders.CoffHeader.Machine switch
            {
                Machine.I386 => "x86",
                Machine.Amd64 => "x64",
                _ => throw new BadImageFormatException()
            };
            var executable = Path.Combine(AppContext.BaseDirectory, "tools", $"LameDllHost-{architecture}.exe");
            if (OperatingSystem.IsWindows() && File.Exists(executable)) return executable;
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException) { }
        throw new AlbumExportException(ExportError.ExternalLame);
    }

    private static async Task<string> LameVersionAsync(string lame, string? host, CancellationToken token)
    {
        try
        {
            var output = await RunAsync(host ?? lame, host is null ? ["--version"] : [lame, "version"], token).ConfigureAwait(false);
            var version = Regex.Match(output, @"(?im)^\s*LAME(?:\s+(?:\d+bits|DLL))?\s+version\s+([0-9][A-Za-z0-9.\-]{0,30})\b");
            if (version.Success) return (host is null ? "LAME " : "LAME DLL ") + version.Groups[1].Value;
        }
        catch (AlbumExportException) { }
        throw new AlbumExportException(ExportError.ExternalLame);
    }

    private static async Task RunLameAsync(string lame, string? host, string staging, string output, AudioEncodingOptions settings,
        Action<Stream> pcm, CancellationToken token)
    {
        try
        {
            IReadOnlyList<string> arguments = host is null
                ? ["--silent", "--noreplaygain", "-r", "-s", "44.1", "--bitwidth", "16",
                    "--signed", "--little-endian", "-m", "j", .. LameOptions(settings), "-", output]
                : [lame, "encode", settings.Mp3Bitrate.ToString(CultureInfo.InvariantCulture),
                    (settings.Mp3Vbr ? settings.Mp3Quality : -1).ToString(CultureInfo.InvariantCulture), output];
            await RunAsync(host ?? lame, arguments, token, pcm, staging).ConfigureAwait(false);
        }
        catch (AlbumExportException) { throw new AlbumExportException(ExportError.ExternalLame); }
    }

    private static void CopyWavePcm(string source, Stream target, CancellationToken token)
    {
        using var wav = File.OpenRead(source);
        var (_, remaining) = CdWave.FindPcm(wav);
        var buffer = new byte[81920];
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            var count = Math.Min(remaining, buffer.Length);
            wav.ReadExactly(buffer.AsSpan(0, count));
            target.Write(buffer, 0, count);
            remaining -= count;
        }
    }

    private static async Task<string> RunAsync(string executable, IReadOnlyList<string> args, CancellationToken token,
        Action<Stream>? pcm = null, string? workingDirectory = null)
    {
        token.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            RedirectStandardInput = pcm is not null, WorkingDirectory = workingDirectory ?? ""
        } };
        foreach (var arg in args) process.StartInfo.ArgumentList.Add(arg);
        try { process.Start(); }
        catch (Win32Exception) { throw new AlbumExportException(ExportError.EncoderMissing); }
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var stop = token.Register(() => StopEncoder(process));
        try
        {
            if (pcm is not null)
            {
                using var input = process.StandardInput.BaseStream;
                pcm(input);
            }
            await process.WaitForExitAsync(token).ConfigureAwait(false);
        }
        catch
        {
            StopEncoder(process);
            await process.WaitForExitAsync().ConfigureAwait(false);
            await Task.WhenAll(output, errors).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            throw;
        }
        token.ThrowIfCancellationRequested();
        await errors.ConfigureAwait(false);
        if (process.ExitCode != 0) throw new AlbumExportException(ExportError.EncodeFailed);
        return await output.ConfigureAwait(false);
    }

    private static void StopEncoder(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
    }

    private static void TryCleanup(Action action)
    {
        try { action(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
