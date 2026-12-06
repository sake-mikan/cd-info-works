using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Ripping;

namespace CDInfoWorks.Infrastructure.Ripping;

/// <summary>Requires two identical reads per block. Drive caches can repeat bad data.</summary>
public sealed class RepeatedReadRipper(ICdAudioSource source) : ISecureRipper
{
    private const int BlockSectors = SecureSectorReader.BlockSectors;

    public Task<RipResult> RipAsync(RipRequest request, IProgress<RipProgress>? progress, CancellationToken cancellationToken) =>
        Task.Run(() => Rip(request, progress, cancellationToken));

    public static bool Supports(DiscToc toc) => toc.Tracks[0] is { Number: 1, StartLba: >= 0 } &&
        toc.LeadOutLba <= 450_000 && toc.Tracks.All(t => t.Kind == TrackKind.Audio);

    private RipResult Rip(RipRequest request, IProgress<RipProgress>? progress, CancellationToken token)
    {
        var disc = request.Toc;
        var selected = Validate(request);
        var root = Path.GetFullPath(request.WorkingDirectory);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Select an existing output folder.");

        var report = new RipQualityReport("WAV (PCM)", request);
        var name = $"CDInfoWorks-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
        var output = Path.Combine(root, name);
        var staging = Path.Combine(root, "." + name + ".partial");
        var created = new List<string>();
        try
        {
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(staging);
            if (request.IndependentTest) TestDisc(request, selected, report, progress, token);
            report.Stage = "copy-read";
            using var session = source.Open(request.Drive, token);
            CheckSameDisc(session, disc, token);
            var tracks = ImmutableArray.CreateBuilder<TrackReadResult>();
            for (var i = 0; i < disc.Tracks.Length; i++)
            {
                var track = disc.Tracks[i];
                if (!selected.Contains(track.Number)) continue;
                var end = i + 1 < disc.Tracks.Length ? disc.Tracks[i + 1].StartLba : disc.LeadOutLba;
                var filename = $"Track{track.Number:00}.wav";
                var path = Path.Combine(staging, filename);
                report.Stage = "write-wav";
                using (var wave = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created.Add(path);
                    wave.Write(CdWave.Header(checked((end - track.StartLba) * CdWave.BytesPerSector)));
                    var result = WriteTrack(session, disc, track, end, request.Settings, wave, progress, report, false, token);
                    tracks.Add(result with { PcmPath = Path.Combine(output, filename) });
                }
                if (request.TrackTags?.TryGetValue(track.Number, out var tags) == true)
                {
                    token.ThrowIfCancellationRequested();
                    report.Stage = "write-tags";
                    progress?.Report(new(track.Number, 0, 0) { Stage = RipProgressStage.WritingTags });
                    var tagEditor = new Metadata.AudioTagEditor();
                    var skipped = new List<Metadata.AudioTagValueException>();
                    tagEditor.SaveSkippingRejected(tagEditor.Read(path), tags, skipped);
                    foreach (var error in skipped) report.AddTagWarning(track.Number, error);
                }
                report.AddOutput(track.Number, path);
                ReportTrackComplete(progress, track.Number, end - track.StartLba);
            }

            report.Stage = "copy-read";
            CheckSameDisc(session, disc, token);
            report.CopyReadCompleted = true;
            progress?.Report(new(0, 0, 0) { Stage = RipProgressStage.Saving });
            report.Stage = "write-log";
            var rip = new RipResult(RipStatus.Completed, tracks.ToImmutable(), Path.Combine(output, "rip.json"))
            {
                AppliedReadOffsetSamples = request.Settings.ReadOffsetSamples, DriveName = request.DriveName, ReadSettings = request.Settings,
                QualityLogPath = request.SaveAlbumLogs ? Path.Combine(output, RipQualityLog.FileName) : null,
                IndependentResults = report.IndependentResults
            };
            var log = Path.Combine(staging, "rip.json");
            using (var stream = new FileStream(log, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created.Add(log);
                JsonSerializer.Serialize(stream, new
                {
                    Method = "two agreeing reads per block", request.Settings.ReadOffsetSamples, request.Settings.SwapSampleBytes,
                    request.Settings.EvictDriveCache, request.Settings.UseC2Pointers, request.Settings.AlignReadOverlaps,
                    request.Settings.OverreadDiscEdges,
                    disc.LeadOutLba, MusicBrainzDiscId = Metadata.DiscIdentifiers.MusicBrainz(disc), rip.DriveName, rip.IndependentResults,
                    Tracks = rip.Tracks.Select(t => new { t.TrackNumber, File = Path.GetFileName(t.PcmPath), t.Samples, t.Sha256, t.Issues })
                });
            }
            if (request.SaveAlbumLogs)
            {
                created.Add(Path.Combine(staging, RipQualityLog.FileName));
                report.WriteCompleted(staging);
            }
            token.ThrowIfCancellationRequested();
            report.Stage = "publish";
            Directory.Move(staging, output);
            return rip;
        }
        catch (Exception ex)
        {
            foreach (var path in created) TryCleanup(() => File.Delete(path));
            TryCleanup(() => Directory.Delete(staging));
            report.WriteFailure(root, ex, token);
            throw;
        }
    }

    /// <summary>Streams each selected track as 44.1 kHz, 16-bit little-endian stereo PCM in disc order.</summary>
    /// <remarks>The encoder must invoke the supplied writer once before its task completes.</remarks>
    public Task<IReadOnlyList<AccurateRipTrackResult>> ReadPcmAsync(RipRequest request,
        Func<int, Action<Stream>, CancellationToken, Task> encodeTrack, IProgress<RipProgress>? progress, CancellationToken token) =>
        ReadPcmAsync(request, encodeTrack, progress, new RipQualityReport("PCM", request), token);

    internal Task<IReadOnlyList<AccurateRipTrackResult>> ReadPcmAsync(RipRequest request,
        Func<int, Action<Stream>, CancellationToken, Task> encodeTrack, IProgress<RipProgress>? progress, RipQualityReport report,
        CancellationToken token, int? firstAudioLba = null) =>
        Task.Run<IReadOnlyList<AccurateRipTrackResult>>(async () =>
        {
            var selected = Validate(request);
            var disc = request.Toc;
            var checksums = new List<AccurateRipTrackResult>();
            if (request.IndependentTest) TestDisc(request, selected, report, progress, token, firstAudioLba);
            report.Stage = "copy-read";
            using var session = source.Open(request.Drive, token);
            CheckSameDisc(session, disc, token);
            for (var i = 0; i < disc.Tracks.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var track = disc.Tracks[i];
                if (!selected.Contains(track.Number)) continue;
                var end = i + 1 < disc.Tracks.Length ? disc.Tracks[i + 1].StartLba : disc.LeadOutLba;
                ObservePcm? observePcm = null;
#if CDINFOWORKS_ACCURATERIP
                var frames = (end - track.StartLba) * CdWave.FramesPerSector;
                var startFrame = i == 0 ? AccurateRipVerifier.FirstTrackSkip : 0;
                var endFrame = i + 1 == disc.Tracks.Length ? frames - AccurateRipVerifier.LastTrackSkip : frames;
                var window = request.Settings.ReadOffsetSamples is not null && startFrame < endFrame
                    ? new AccurateRipWindow(startFrame, endFrame) : null;
                if (window is not null) observePcm = window.Append;
#endif
                report.Stage = "encode";
                await encodeTrack(track.Number, stream =>
                {
                    WriteTrack(session, disc, track, end, request.Settings, stream, progress, report, false, token, observePcm, firstAudioLba);
                    report.Stage = "encode";
                    var sectors = end - track.StartLba;
                    progress?.Report(new(track.Number, sectors, sectors) { Stage = RipProgressStage.Encoding });
                },
                    token).ConfigureAwait(false);
#if CDINFOWORKS_ACCURATERIP
                if (window is not null)
                    checksums.Add(new(track.Number, VerificationStatus.NotVerified, null, window.Sums.V1, window.Sums.V2));
                report.LocalChecksums = checksums;
#endif
                ReportTrackComplete(progress, track.Number, end - track.StartLba);
            }
            report.Stage = "copy-read";
            CheckSameDisc(session, disc, token);
            report.CopyReadCompleted = true;
            token.ThrowIfCancellationRequested();
            return checksums.Count == selected.Count ? checksums : [];
        }, token);

    private void TestDisc(RipRequest request, HashSet<int> selected, RipQualityReport report, IProgress<RipProgress>? progress,
        CancellationToken token, int? firstAudioLba = null)
    {
        report.Stage = "test-read";
        using var session = source.Open(request.Drive, token);
        var disc = request.Toc;
        CheckSameDisc(session, disc, token);
        for (var i = 0; i < disc.Tracks.Length; i++)
        {
            var track = disc.Tracks[i];
            if (!selected.Contains(track.Number)) continue;
            var end = i + 1 < disc.Tracks.Length ? disc.Tracks[i + 1].StartLba : disc.LeadOutLba;
            WriteTrack(session, disc, track, end, request.Settings, Stream.Null, progress, report, true, token,
                firstAudioLba: firstAudioLba);
        }
        CheckSameDisc(session, disc, token);
    }

    private static void ReportTrackComplete(IProgress<RipProgress>? progress, int track, int sectors) =>
        progress?.Report(new(track, sectors, sectors) { TrackComplete = true });

    private static HashSet<int> Validate(RipRequest request)
    {
        var disc = request.Toc;
        var offset = request.Settings.ReadOffsetSamples ?? 0;
        if (!Supports(disc) ||
            offset is < -DriveReadSettings.MaximumOffsetSamples or > DriveReadSettings.MaximumOffsetSamples)
            throw new NotSupportedException("This disc layout or read setting is unsupported.");
        var selected = request.TrackNumbers.ToHashSet();
        if (selected.Count == 0 || selected.Count != request.TrackNumbers.Length || selected.Any(n => n < 1 || n > disc.Tracks.Length))
            throw new ArgumentException("Invalid track selection.", nameof(request));
        return selected;
    }

    private static TrackReadResult WriteTrack(ICdAudioSession session, DiscToc disc, TocTrack track, int end,
        DriveReadSettings settings, Stream output, IProgress<RipProgress>? progress, RipQualityReport report, bool test, CancellationToken token,
        ObservePcm? observePcm = null, int? firstAudioLba = null)
    {
        const int frames = CdWave.FramesPerSector;
        const int frameBytes = CdWave.BytesPerFrame;
        var sectors = end - track.StartLba;
        progress?.Report(new(track.Number, 0, sectors) { TestPass = test });
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var issues = ImmutableArray.CreateBuilder<ReadIssue>();
        var block = new byte[BlockSectors * CdWave.BytesPerSector];
        var bufferA = new byte[(BlockSectors + 1) * CdWave.BytesPerSector];
        var discStart = firstAudioLba ?? disc.Tracks[0].StartLba;
        var reader = new SecureSectorReader(session, discStart, disc.LeadOutLba, track.Number, settings, issues, token);
        var done = 0;
        try
        {
            for (; done < sectors;)
            {
                report.Stage = test ? "test-read" : "copy-read";
                token.ThrowIfCancellationRequested();
                var count = Math.Min(BlockSectors, sectors - done);
                var pcm = block.AsSpan(0, count * CdWave.BytesPerSector);
                var start = (track.StartLba + done) * frames + (settings.ReadOffsetSamples ?? 0);
                var finish = start + count * frames;
                var physicalStart = Math.Clamp(discStart * frames, start, finish);
                var physicalEnd = Math.Clamp(disc.LeadOutLba * frames, start, finish);
                if (physicalStart != start || physicalEnd != start + count * frames)
                {
                    pcm.Clear();
                    var leading = physicalStart == start ||
                        settings.OverreadDiscEdges && TryReadEdge(session, reader, start, pcm[..((physicalStart - start) * frameBytes)], token);
                    var trailing = physicalEnd == finish ||
                        settings.OverreadDiscEdges && TryReadEdge(session, reader, physicalEnd, pcm[((physicalEnd - start) * frameBytes)..], token);
                    var lba = track.StartLba + done;
                    if (settings.OverreadDiscEdges && ((physicalStart != start && leading) || (physicalEnd != finish && trailing)))
                        issues.Add(new(track.Number, lba, count, "disc-edge-overread"));
                    if (!leading || !trailing)
                        issues.Add(new(track.Number, lba, count, "disc-edge-zero-padding"));
                }
                if (physicalEnd > physicalStart)
                {
                    var readLba = physicalStart / frames;
                    var bytes = ((physicalEnd + frames - 1) / frames - readLba) * CdWave.BytesPerSector;
                    var read = bufferA.AsSpan(0, bytes);
                    reader.Read(readLba, read);
                    read.Slice((physicalStart - readLba * frames) * frameBytes, (physicalEnd - physicalStart) * frameBytes)
                        .CopyTo(pcm[((physicalStart - start) * frameBytes)..]);
                }
                if (settings.SwapSampleBytes)
                    for (var i = 0; i < pcm.Length; i += 2) (pcm[i], pcm[i + 1]) = (pcm[i + 1], pcm[i]);
                if (!test) report.Stage = "write-pcm";
                output.Write(pcm);
                observePcm?.Invoke(pcm, done * frames);
                hash.AppendData(pcm);
                done += count;
                progress?.Report(new(track.Number, done, sectors) { TestPass = test });
            }
            var result = new TrackReadResult(track.Number, "", Convert.ToHexString(hash.GetHashAndReset()), (long)sectors * frames, issues.ToImmutable());
            report.AddTrack(test, result);
            return result;
        }
        catch
        {
            report.AddTrack(test, new(track.Number, "", "", (long)done * frames, issues.ToImmutable()), complete: false);
            throw;
        }
    }

    private delegate void ObservePcm(ReadOnlySpan<byte> pcm, int position);

#if CDINFOWORKS_ACCURATERIP
    private sealed class AccurateRipWindow(int start, int end)
    {
        public AccurateRipChecksums Sums { get; private set; }

        public void Append(ReadOnlySpan<byte> pcm, int position)
        {
            var first = Math.Max(position, start);
            var last = Math.Min(position + pcm.Length / CdWave.BytesPerFrame, end);
            if (first < last)
                Sums = AccurateRipVerifier.AccumulateSamples(
                    pcm.Slice((first - position) * CdWave.BytesPerFrame, (last - first) * CdWave.BytesPerFrame), first, Sums);
        }
    }
#endif

    private static bool TryReadEdge(ICdAudioSession session, SecureSectorReader reader, int startFrame, Span<byte> target, CancellationToken token)
    {
        const int frames = CdWave.FramesPerSector;
        const int frameBytes = CdWave.BytesPerFrame;
        var lba = (int)Math.Floor(startFrame / (double)frames);
        var offset = (startFrame - lba * frames) * frameBytes;
        var sectors = (offset + target.Length + CdWave.BytesPerSector - 1) / CdWave.BytesPerSector;
        var first = new byte[sectors * CdWave.BytesPerSector];
        var second = new byte[first.Length];
        if (!session.TryReadDiscEdge(lba, first, token)) return false;
        reader.SeparateEdgeReads();
        if (!session.TryReadDiscEdge(lba, second, token) || !first.AsSpan().SequenceEqual(second)) return false;
        first.AsSpan(offset, target.Length).CopyTo(target);
        return true;
    }

    internal Task<IReadOnlyDictionary<int, int>> ReadCueIndexesAsync(RipRequest request, CancellationToken token) =>
        Task.Run<IReadOnlyDictionary<int, int>>(() =>
        {
            using var session = source.Open(request.Drive, token);
            var disc = request.Toc;
            CheckSameDisc(session, disc, token);
            var indexes = new Dictionary<int, int>();
            for (var i = 0; i < disc.Tracks.Length; i++)
            {
                var track = disc.Tracks[i];
                var tag = (track.Number, 0);
                var low = i == 0 ? 0 : disc.Tracks[i - 1].StartLba + 1;
                var high = track.StartLba - 1;
                var last = high;
                (int Track, int Index)? position = null;
                while (high >= Math.Max(low, last - 7) && position is null)
                    position = session.ReadTrackIndex(high--, token);
                if (position != tag) continue;
                high++;
                var uncertain = false;
                while (low < high)
                {
                    token.ThrowIfCancellationRequested();
                    var middle = low + (high - low) / 2;
                    var probe = middle;
                    position = null;
                    while (probe >= Math.Max(low, middle - 7) && position is null)
                        position = session.ReadTrackIndex(probe--, token);
                    if (position is null) { uncertain = true; break; }
                    probe++;
                    if (position == tag) high = probe;
                    else low = probe + 1;
                }
                // Confirm both sides of the transition before publishing an INDEX 00.
                if (!uncertain && session.ReadTrackIndex(low, token) == tag &&
                    (low == 0 || session.ReadTrackIndex(low - 1, token) is { } preceding && preceding != tag))
                    indexes.Add(track.Number, low);
            }
            CheckSameDisc(session, disc, token);
            return indexes;
        }, token);

    internal Task WriteCueLeadInAsync(RipRequest request, int startLba, Stream output, RipQualityReport report, CancellationToken token) =>
        Task.Run(() =>
        {
            if (startLba < 0 || startLba >= request.Toc.Tracks[0].StartLba)
                throw new ArgumentOutOfRangeException(nameof(startLba));
            var gap = new TocTrack(0, startLba, TrackKind.Audio, false);
            if (request.IndependentTest) WriteGap(Stream.Null, test: true);
            WriteGap(output, test: false);

            void WriteGap(Stream destination, bool test)
            {
                using var session = source.Open(request.Drive, token);
                CheckSameDisc(session, request.Toc, token);
                WriteTrack(session, request.Toc, gap, request.Toc.Tracks[0].StartLba, request.Settings, destination,
                    null, report, test, token, firstAudioLba: startLba);
                CheckSameDisc(session, request.Toc, token);
            }
        }, token);

    private static void CheckSameDisc(ICdAudioSession session, DiscToc expected, CancellationToken token)
    {
        var actual = session.ReadToc(token);
        if (actual.LeadOutLba != expected.LeadOutLba || !actual.Tracks.SequenceEqual(expected.Tracks))
            throw new CdDriveException(CdDriveError.InvalidToc, "The disc changed. Read the TOC again.");
    }

    private static void TryCleanup(Action action)
    {
        try { action(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
