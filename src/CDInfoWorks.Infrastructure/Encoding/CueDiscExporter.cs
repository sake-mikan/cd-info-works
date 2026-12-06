using System.Text;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Encoding;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Domain.Ripping;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Ripping;

namespace CDInfoWorks.Infrastructure.Exporting;

public sealed partial class FfmpegAlbumExporter
{
    public static (string Audio, string Cue) ImageNames(string albumPath, AudioFormat format)
    {
        var stem = Path.GetFileName(albumPath);
        return (stem + Format(format).Extension, stem + ".cue");
    }

    public async Task<DirectAlbumExportResult> ExportImageAsync(AlbumExportOptions request, RepeatedReadRipper ripper,
        RipRequest disc, IProgress<RipProgress>? progress, CancellationToken token)
    {
        var report = new RipQualityReport(request.Format + " + CUE", disc);
        var tagWarnings = new List<ExportTagWarning>();
        var root = Path.GetFullPath(request.Folder);
        var staging = Path.Combine(root, $".CDInfoWorks-{Guid.NewGuid():N}.partial");
        var stagedFiles = new List<string>();
        try
        {
            if (request.Format is not (AudioFormat.Wav or AudioFormat.Flac) || !RepeatedReadRipper.Supports(disc.Toc) ||
                !disc.TrackNumbers.SequenceEqual(disc.Toc.Tracks.Select(track => track.Number)))
                throw new AlbumExportException(ExportError.InvalidFilename);
            if (!request.Encoding.IsValid()) throw new AlbumExportException(ExportError.InvalidEncoding);
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException();

            var albumPath = ExportNaming.AlbumPath(request.AlbumTemplate, null, request.Format, disc.TrackNumbers.Length,
                request.Metadata?.Fields, request.JapaneseGenres, request.UseFullWidthFileNameCharacters);
            var (audioName, cueName) = ImageNames(albumPath, request.Format);
            ExportNaming.ValidateOutputLengths(root, albumPath, staging, [audioName, cueName], request.SaveAlbumLogs);
            IReadOnlyDictionary<int, int>? indexes = null;
            if (disc.Settings.DetectCueIndexes)
            {
                report.Stage = "read-cue-indexes";
                indexes = await ripper.ReadCueIndexesAsync(disc, token).ConfigureAwait(false);
                report.CueIndexZeroCount = indexes.Count;
            }
            var leadIn = indexes?.GetValueOrDefault(1, -1) ?? -1;
            var imageStart = leadIn >= 0 ? leadIn : disc.Toc.Tracks[0].StartLba;
            var pcmBytes = checked((disc.Toc.LeadOutLba - imageStart) * CdWave.BytesPerSector);
            var flac = request.Format == AudioFormat.Flac;
            string? encoder = null;
            if (flac)
            {
                report.Stage = "prepare-encoder";
                encoder = await GetEncoderAsync(request, token).ConfigureAwait(false);
                report.EncoderVersion = await ReadFfmpegVersionAsync(encoder, token).ConfigureAwait(false);
                report.EncoderSettings = "flac " + string.Join(" ", AudioOptions(AudioFormat.Flac, request.Encoding));
            }
            else report.EncoderSettings = "PCM signed 16-bit little-endian, 44100 Hz, stereo";

            Directory.CreateDirectory(staging);
            var audio = Path.Combine(staging, audioName);
            var cue = Path.Combine(staging, cueName);
            var wave = flac ? Path.Combine(staging, ".disc-pcm.wav") : audio;
            stagedFiles.AddRange(flac ? [wave, audio, cue] : [audio, cue]);
            IReadOnlyList<AccurateRipTrackResult> checksums;
            await using (var stream = new FileStream(wave, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await stream.WriteAsync(CdWave.Header(pcmBytes), token).ConfigureAwait(false);
                if (leadIn >= 0) await ripper.WriteCueLeadInAsync(disc, leadIn, stream, report, token).ConfigureAwait(false);
                checksums = await ripper.ReadPcmAsync(disc, (_, write, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    write(stream);
                    return Task.CompletedTask;
                }, progress, report, token, leadIn >= 0 ? leadIn : null).ConfigureAwait(false);
                if (stream.Length != (long)CdWave.HeaderSize + pcmBytes)
                    throw new InvalidDataException("The disc image does not match the TOC.");
            }

            var coverEmbedded = false;
            var coverUnavailable = false;
            if (flac)
            {
                report.Stage = "encode";
                progress?.Report(new(disc.TrackNumbers[^1], 0, 0) { Stage = RipProgressStage.Encoding });
                var arguments = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-n",
                    "-protocol_whitelist", "file", "-f", "wav", "-i", wave, "-map", "0:a:0", "-map_metadata", "-1", "-c:a", "flac" };
                arguments.AddRange(AudioOptions(AudioFormat.Flac, request.Encoding));
                arguments.AddRange(["-f", "flac", audio]);
                await RunAsync(encoder!, arguments, token).ConfigureAwait(false);
                File.Delete(wave);

                var cover = request.IncludeCover ? request.ChosenCover : null;
                var candidates = request.Metadata?.Candidates ?? [];
                if (request.IncludeCover && cover is null &&
                    CoverArtArchive.ExactReleaseId(MetadataComparison.UnambiguousMusicBrainzRelease(candidates)) is Guid release)
                {
                    try { cover = await artwork.GetFrontAsync(release, token).ConfigureAwait(false); }
                    catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException) { }
                    coverUnavailable = cover is null;
                }
                var albumFields = request.Metadata?.Fields.Where(entry => entry.Key.TrackNumber is null)
                    .ToDictionary(entry => entry.Key, entry => entry.Value);
                var tags = BuildTags(albumFields, candidates, 1, disc.TrackNumbers.Length, request.JapaneseGenres)
                    .Where(entry => entry.Key != "track").ToDictionary(entry => entry.Key, entry => entry.Value);
                if (tags.TryGetValue("album_artist", out var performer)) tags["artist"] = performer;
                if (tags.Count != 0 || cover is not null)
                {
                    token.ThrowIfCancellationRequested();
                    var editor = new AudioTagEditor();
                    var snapshot = editor.Read(audio);
                    var image = cover is null ? null : new AudioTagImage(cover.Bytes, cover.Extension == ".png" ? "image/png" : "image/jpeg");
                    var skipped = new List<AudioTagValueException>();
                    editor.SaveSkippingRejected(snapshot, new(AudioTagEditor.ProjectFields(snapshot, tags).ToArray(), image is not null, image), skipped);
                    foreach (var error in skipped)
                    {
                        // The disc image carries album-level tags only; track 0 stands for the whole image.
                        report.AddTagWarning(0, error);
                        tagWarnings.Add(new(0, error.Field));
                    }
                    coverEmbedded = image is not null;
                }
            }

            report.Stage = "write-cue";
            var imageBytes = new FileInfo(audio).Length;
            if (imageBytes <= 0) throw new AlbumExportException(ExportError.EncodeFailed);
            await File.WriteAllTextAsync(cue, BuildCue(disc.Toc, audioName, request.Metadata?.Fields, request.JapaneseGenres, indexes),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), token).ConfigureAwait(false);
            report.ImageOutputBytes = imageBytes;
            progress?.Report(new(0, 0, 0) { Stage = RipProgressStage.Saving });
            if (request.SaveAlbumLogs)
            {
                stagedFiles.Add(Path.Combine(staging, RipQualityLog.FileName));
                report.WriteCompleted(staging);
            }
            token.ThrowIfCancellationRequested();
            report.Stage = "publish";
            var parent = ExportNaming.ResolveParent(root, albumPath);
            var final = ExportNaming.Publish(staging, parent, Path.GetFileName(albumPath));
            return new(new(final, coverEmbedded, coverUnavailable)
            {
                QualityLogPath = request.SaveAlbumLogs ? Path.Combine(final, RipQualityLog.FileName) : null,
                NumberedFolder = Path.GetFileName(final) != Path.GetFileName(albumPath),
                IndependentResults = report.IndependentResults,
                TagWarnings = [.. tagWarnings]
            }, checksums);
        }
        catch (Exception ex)
        {
            foreach (var file in stagedFiles) TryCleanup(() => File.Delete(file));
            TryCleanup(() => Directory.Delete(staging));
            report.WriteFailure(request.Folder, ex, token, ex is AlbumExportException export ? export.Error.ToString() : null);
            throw;
        }
    }

    internal static string BuildCue(DiscToc toc, string audio, IReadOnlyDictionary<FieldKey, FieldSelection>? fields,
        bool japaneseGenres, IReadOnlyDictionary<int, int>? indexes = null)
    {
        var text = new StringBuilder();
        void Line(string line) => text.Append(line).Append("\r\n");
        static string Quoted(string value) => "\"" + new string(value.Select(c => char.IsControl(c) ? ' ' : c == '"' ? '”' : c).ToArray()) + "\"";
        string? Get(MetadataField field, int? track = null) => fields?.GetValueOrDefault(new(field, track))?.Value;
        void Add(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) Line(name + " " + Quoted(value));
        }
        if (Get(MetadataField.Barcode) is { Length: 13 } catalog && catalog.All(char.IsAsciiDigit)) Line("CATALOG " + catalog);
        Add("REM DATE", Get(MetadataField.ReleaseYear) ?? MetadataComparison.Year(Get(MetadataField.ReleaseDate)));
        Add("REM GENRE", Get(MetadataField.Genre) is { } genre ? GenreNames.ForField(MetadataField.Genre, genre, japaneseGenres) : null);
        Add("PERFORMER", Get(MetadataField.AlbumArtist));
        Add("TITLE", Get(MetadataField.AlbumTitle));
        Line($"FILE {Quoted(audio)} WAVE");
        var origin = indexes?.GetValueOrDefault(1, toc.Tracks[0].StartLba) ?? toc.Tracks[0].StartLba;
        foreach (var track in toc.Tracks)
        {
            Line(FormattableString.Invariant($"  TRACK {track.Number:00} AUDIO"));
            Add("    TITLE", Get(MetadataField.TrackTitle, track.Number));
            Add("    PERFORMER", Get(MetadataField.TrackArtist, track.Number));
            Add("    SONGWRITER", Get(MetadataField.Lyricist, track.Number));
            Add("    REM COMPOSER", Get(MetadataField.Composer, track.Number));
            Add("    REM ARRANGER", Get(MetadataField.Arranger, track.Number));
            if (track.PreEmphasis) Line("    FLAGS PRE");
            if (Get(MetadataField.Isrc, track.Number)?.Replace("-", "", StringComparison.Ordinal) is { Length: 12 } isrc &&
                isrc.All(char.IsAsciiLetterOrDigit)) Line("    ISRC " + isrc.ToUpperInvariant());
            if (indexes?.TryGetValue(track.Number, out var gap) == true) Index(0, gap - origin);
            Index(1, track.StartLba - origin);
        }
        return text.ToString();

        void Index(int index, int sector) =>
            Line(FormattableString.Invariant($"    INDEX {index:00} {sector / 4500:00}:{sector / 75 % 60:00}:{sector % 75:00}"));
    }
}
