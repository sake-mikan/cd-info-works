using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Encoding;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Domain.Ripping;
using CDInfoWorks.Infrastructure.Exporting;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Ripping;

namespace CDInfoWorks.Tests;

public sealed class RippingAndAccurateRipTests : IDisposable
{
    private readonly string output = Directory.CreateTempSubdirectory("cdinfoworks-test-").FullName;
    private static DiscToc Disc() => new([new(1, 0, TrackKind.Audio, false), new(2, 12, TrackKind.Audio, false)], 24);

    private sealed class AudioSource(DiscToc toc, Func<int, int, uint> sample, Action<int>? onRead = null) : ICdAudioSource, ICdAudioSession
    {
        public int Reads { get; private set; }
        public int Opens { get; private set; }
        public int TocReads { get; private set; }
        public DiscToc? ReplacementToc { get; init; }
        public Func<int, int, bool>? ReadFails { get; init; }
        public Func<int, bool>? HasC2Error { get; init; }
        public Func<int, (int Track, int Index)?>? IndexAt { get; init; }
        public bool SupportsEdgeRead { get; init; }
        public List<(int Lba, int Count)> Requests { get; } = [];
        public ICdAudioSession Open(DriveId drive, CancellationToken token) { Opens++; return this; }
        public DiscToc ReadToc(CancellationToken token) => ++TocReads > 1 ? ReplacementToc ?? toc : toc;
        public void ReadSectors(int startLba, Span<byte> destination, CancellationToken token)
        {
            Reads++;
            onRead?.Invoke(Reads);
            var count = destination.Length / CdWave.BytesPerSector;
            Requests.Add((startLba, count));
            if (ReadFails?.Invoke(startLba, count) == true) throw new IOException("Fixture read failed.");
            for (var i = 0; i < destination.Length / 4; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(destination[(4 * i)..], sample(startLba * 588 + i, Reads));
        }
        public bool TryReadWithC2(int lba, Span<byte> destination, Span<bool> suspectSectors, CancellationToken token)
        {
            if (HasC2Error is null) return false;
            ReadSectors(lba, destination, token);
            suspectSectors.Fill(HasC2Error(Reads));
            return true;
        }
        public bool TryReadDiscEdge(int lba, Span<byte> destination, CancellationToken token)
        {
            if (!SupportsEdgeRead) return false;
            ReadSectors(lba, destination, token);
            return true;
        }
        public (int Track, int Index)? ReadTrackIndex(int lba, CancellationToken token) => IndexAt?.Invoke(lba);
        public void Dispose() { }
    }

    private Task<RipResult> Rip(AudioSource source, int? offset, CancellationToken token = default, bool saveAlbumLogs = false) =>
        new RepeatedReadRipper(source).RipAsync(new(new("D:"), Disc(), [1, 2], new(offset), output)
            { SaveAlbumLogs = saveAlbumLogs }, null, token);

    [Theory]
    [InlineData(6)]
    [InlineData(-6)]
    public async Task OffsetCrossesTrackBoundaryAndOnlyPadsOutsideDisc(int offset)
    {
        var source = new AudioSource(Disc(), (index, _) => (uint)(index + 1));
        var result = await Rip(source, offset);
        Assert.Equal(4, source.Reads);
        Assert.Equal(2, source.TocReads);
        Assert.Equal(offset, result.AppliedReadOffsetSamples);
        Assert.True(File.Exists(result.LogPath));
        Assert.Null(result.QualityLogPath);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(result.LogPath)!, "*.txt"));
        foreach (var track in result.Tracks)
        {
            var file = File.ReadAllBytes(track.PcmPath);
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(file, 0, 4));
            Assert.Equal(44100, BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(24)));
            Assert.Equal(12 * 2352, BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(40)));
            var start = (track.TrackNumber - 1) * 12 * 588 + offset;
            for (var i = 0; i < 12 * 588; i++)
            {
                var physical = start + i;
                var expected = physical is < 0 or >= 24 * 588 ? 0u : (uint)(physical + 1);
                Assert.Equal(expected, BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(44 + 4 * i)));
            }
            Assert.Equal(Convert.ToHexString(SHA256.HashData(file.AsSpan(44))), track.Sha256);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(6)]
    [InlineData(-6)]
    public async Task DirectReadStreamsTheSamePcmAndChecksumsWithoutCreatingFiles(int? offset)
    {
        static uint Sample(int position, int _) => 0x98765432u + (uint)position;
        var wave = await Rip(new AudioSource(Disc(), Sample), offset);
        var entriesBefore = Directory.GetFileSystemEntries(output);
        var source = new AudioSource(Disc(), Sample);
        var numbers = new List<int>();
        var sums = await new RepeatedReadRipper(source).ReadPcmAsync(new(new("D:"), Disc(), [2, 1], new(offset), output),
            (number, write, _) =>
            {
                numbers.Add(number);
                using var buffer = new MemoryStream();
                write(buffer);
                var waveBytes = File.ReadAllBytes(wave.Tracks[number - 1].PcmPath);
                Assert.Equal(waveBytes[44..], buffer.ToArray());
                return Task.CompletedTask;
            }, null, default);
        Assert.Equal(new[] { 1, 2 }, numbers);
        Assert.Equal(entriesBefore, Directory.GetFileSystemEntries(output));
        Assert.Equal(2, source.TocReads);
#if CDINFOWORKS_ACCURATERIP
        if (offset is null) Assert.Empty(sums);
        else
        {
            using var http = new HttpClient(new StubHttp(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
            var verifier = new AccurateRipVerifier(http, TestAgent.Value);
            var fromWave = await verifier.VerifyAsync(Disc(), wave, default);
            var fromPcm = await verifier.VerifyChecksumsAsync(Disc(), sums, default);
            Assert.Equal(fromWave.Tracks.ToArray(), fromPcm.Tracks.ToArray());
        }
#else
        Assert.Empty(sums);
#endif
    }

    [Theory]
    [InlineData(false, "Disc_image")]
    [InlineData(true, "Disc，image")]
    public async Task CueAndWaveContainOneContinuousImageAndKeepTrackChecksums(bool fullWidth, string expectedStem)
    {
        static uint Sample(int position, int _) => (uint)(position + 1);
        var baseline = await Rip(new AudioSource(Disc(), Sample), 6);
        using var http = new HttpClient(new StubHttp(_ => throw new InvalidOperationException("No artwork lookup expected.")));
        var exporter = new FfmpegAlbumExporter(new CoverArtArchive(http));
        var options = new AlbumExportOptions(null, AudioFormat.Wav, output, new Dictionary<int, string>(), null, false)
        {
            AlbumTemplate = "Disc:image", SaveAlbumLogs = true, UseFullWidthFileNameCharacters = fullWidth
        };
        var request = new RipRequest(new("D:"), Disc(), [1, 2], new(6), output) { IndependentTest = true };
        var result = await exporter.ExportImageAsync(options, new(new AudioSource(Disc(), Sample)), request, null, default);
        var audio = Assert.Single(Directory.GetFiles(result.Export.Folder, "*.wav"));
        var cuePath = Assert.Single(Directory.GetFiles(result.Export.Folder, "*.cue"));
        Assert.Equal(expectedStem, Path.GetFileName(result.Export.Folder));
        Assert.Equal(expectedStem + ".wav", Path.GetFileName(audio));
        Assert.Equal(expectedStem + ".cue", Path.GetFileName(cuePath));
        var cue = await File.ReadAllTextAsync(cuePath);
        Assert.Contains($"FILE \"{expectedStem}.wav\" WAVE\r\n  TRACK 01 AUDIO\r\n    INDEX 01 00:00:00\r\n", cue);
        Assert.Contains("  TRACK 02 AUDIO\r\n    INDEX 01 00:00:12\r\n", cue);
        var image = await File.ReadAllBytesAsync(audio);
        Assert.Equal(24 * CdWave.BytesPerSector, BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(40)));
        Assert.Equal(baseline.Tracks.SelectMany(track => File.ReadAllBytes(track.PcmPath).Skip(CdWave.HeaderSize)), image.Skip(CdWave.HeaderSize));
        Assert.Equal(RippingFeatures.AccurateRip ? 2 : 0, result.Checksums.Count);
        Assert.Equal(2, result.Export.IndependentResults.Length);
        Assert.All(result.Export.IndependentResults, track => Assert.True(track.Match));
        var log = await File.ReadAllTextAsync(result.Export.QualityLogPath!);
        Assert.Contains("Disc image output bytes", log);
        Assert.Equal(RippingFeatures.AccurateRip, log.Contains("AccurateRip", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CueExportRejectsAnOverlongPathBeforeReadingSectors()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var http = new HttpClient();
        var exporter = new FfmpegAlbumExporter(new CoverArtArchive(http));
        var source = new AudioSource(Disc(), (_, _) => throw new InvalidOperationException("Unexpected sector read."));
        var options = new AlbumExportOptions(null, AudioFormat.Wav, output, new Dictionary<int, string>(), null, false)
        {
            AlbumTemplate = string.Join("/", new string('a', 100), new string('b', 100), new string('c', 100))
        };
        var request = new RipRequest(new("D:"), Disc(), [1, 2], new(6), output);

        var error = await Assert.ThrowsAsync<AlbumExportException>(() =>
            exporter.ExportImageAsync(options, new(source), request, null, default));

        Assert.Equal(ExportError.PathTooLong, error.Error);
        Assert.Equal(0, source.TocReads);
        Assert.Empty(Directory.EnumerateDirectories(output));
    }

    [Fact]
    public async Task ReadingFailureDoesNotPublishEitherImageFile()
    {
        using var http = new HttpClient();
        var exporter = new FfmpegAlbumExporter(new CoverArtArchive(http));
        var options = new AlbumExportOptions(null, AudioFormat.Wav, output, new Dictionary<int, string>(), null, false);
        var request = new RipRequest(new("D:"), Disc(), [1, 2], new(0), output);
        await Assert.ThrowsAsync<IOException>(() => exporter.ExportImageAsync(options,
            new(new AudioSource(Disc(), (_, read) => (uint)read)), request, null, default));
        Assert.Empty(Directory.EnumerateDirectories(output));
        Assert.EndsWith(".txt", Assert.Single(Directory.EnumerateFiles(output)));
    }

    [Fact]
    public async Task WavOutputCanIncludeImportedSortTagsAndCoverWithoutChangingAccurateRip()
    {
        var baseline = await Rip(new AudioSource(Disc(), (index, _) => (uint)(index + 1)), 6);
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a/6UAAAAASUVORK5CYII=");
        var request = new RipRequest(new("D:"), Disc(), [1, 2], new(6), output)
        {
            TrackTags = new Dictionary<int, AudioTagChange>
            {
                [1] = new([new(AudioTagField.TitleSort, "TitleSort", ["よみ"])], true, new(png, "image/png"))
            }
        };
        var tagged = await new RepeatedReadRipper(new AudioSource(Disc(), (index, _) => (uint)(index + 1))).RipAsync(request, null, default);
        var read = new AudioTagEditor().Read(tagged.Tracks[0].PcmPath);
        Assert.Equal("よみ", read.Fields.Single(field => field.Field == AudioTagField.TitleSort).Values.Single());
        Assert.Equal(png, read.Cover!.Data);
        using (var pcm = CdWave.OpenChecked(tagged.Tracks[0], checked((int)tagged.Tracks[0].Samples), default))
            Assert.Equal(baseline.Tracks[0].Sha256, tagged.Tracks[0].Sha256);
#if CDINFOWORKS_ACCURATERIP
        using var http = new HttpClient(new StubHttp(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var verifier = new AccurateRipVerifier(http, TestAgent.Value);
        var original = await verifier.VerifyAsync(Disc(), baseline, default);
        var after = await verifier.VerifyAsync(Disc(), tagged, default);
        Assert.Equal(VerificationStatus.NotFound, after.Status);
        Assert.Equal(original.Tracks.ToArray(), after.Tracks.ToArray());
#endif
    }

    [Fact]
    public async Task DisagreeingReadsAreRetriedAndNeverPublishedIfTheyKeepChanging()
    {
        var source = new AudioSource(Disc(), (_, read) => (uint)read);
        var error = await Assert.ThrowsAsync<IOException>(() => Rip(source, 0));
        Assert.Equal(12, source.Reads);
        Assert.All(source.Requests.Skip(6), request => Assert.Equal((0, 1), request));
        Assert.Empty(Directory.EnumerateDirectories(output));
        var path = Assert.Single(Directory.EnumerateFiles(output));
        Assert.Equal(path, RipQualityLog.FailurePath(error));
        var text = await File.ReadAllTextAsync(path);
        Assert.Contains("Read: Failed", text);
        Assert.Contains("read-disagreed", text);
        Assert.Contains("read-failed", text);
        Assert.Contains("max attempts=6", text);
    }

    [Fact]
    public async Task RetriesSingleSectorsWhenTheDriveCannotReadTheWholeBlock()
    {
        var toc = Disc();
        static uint Sample(int frame, int _) => (uint)(frame + 1);
        var source = new AudioSource(toc, Sample) { ReadFails = (lba, count) => lba == 0 && count > 1 };
        var result = await new RepeatedReadRipper(source).RipAsync(new(new("D:"), toc, [1], new(0), output), null, default);
        var expected = await Rip(new AudioSource(toc, Sample), 0);
        var track = Assert.Single(result.Tracks);
        Assert.Equal(expected.Tracks[0].Sha256, track.Sha256);
        Assert.Contains(track.Issues, issue => issue.Code == "read-recovered-by-sector");
        Assert.DoesNotContain(track.Issues, issue => issue.Code == "read-failed");
    }

    [Fact]
    public async Task CacheEvictionSeparatesReadPassesAndReportsInsufficientAudio()
    {
        var shortDisc = Disc();
        var longDisc = new DiscToc([new(1, 0, TrackKind.Audio, false), new(2, 16, TrackKind.Audio, false)], 4300);
        foreach (var toc in new[] { shortDisc, longDisc })
        {
            var source = new AudioSource(toc, (frame, _) => (uint)(frame + 1));
            var rip = await new RepeatedReadRipper(source).RipAsync(
                new(new("D:"), toc, [1], new(0) { EvictDriveCache = true }, output), null, default);
            var second = source.Requests.FindIndex(1, request => request.Lba == 0);
            Assert.True(second > 1);
            var intervening = source.Requests.Skip(1).Take(second - 1).Sum(request => request.Count);
            var shortfall = Assert.Single(rip.Tracks).Issues.Any(issue => issue.Code == "cache-eviction-incomplete");
            Assert.Equal(toc == shortDisc, shortfall);
            if (!shortfall) Assert.True(intervening >= 4096);
        }
    }

    [Fact]
    public async Task CacheEvictionForcesFreshAudioAfterARepeatedStaleRead()
    {
        var toc = new DiscToc([new(1, 0, TrackKind.Audio, false), new(2, 16, TrackKind.Audio, false)], 4300);
        var ripper = new RepeatedReadRipper(new AudioSource(toc, (frame, _) => (uint)(frame + 1)));
        var request = new RipRequest(new("D:"), toc, [1], new(0), output);
        var reference = Assert.Single((await ripper.RipAsync(request, null, default)).Tracks);
        async Task<TrackReadResult> ReadWithCache(bool evict)
        {
            AudioSource? fixture = null;
            fixture = new AudioSource(toc, (frame, _) =>
            {
                // The drive keeps returning the initial bad block until enough other sectors have been read.
                var stale = frame < 16 * 588 && fixture!.Requests.Where(read => read.Lba > 0).Sum(read => read.Count) < 4096;
                return (uint)(frame + 1 + (stale ? 100 : 0));
            });
            var result = await new RepeatedReadRipper(fixture).RipAsync(request with
            { Settings = new(0) { EvictDriveCache = evict } }, null, default);
            return Assert.Single(result.Tracks);
        }
        Assert.NotEqual(reference.Sha256, (await ReadWithCache(false)).Sha256);
        var fresh = await ReadWithCache(true);
        Assert.Equal(reference.Sha256, fresh.Sha256);
        Assert.Contains(fresh.Issues, issue => issue.Code == "read-disagreed");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C2MarksCauseRereadsAndAnUnsupportedDriveUsesNormalReads(bool supported)
    {
        var toc = Disc();
        var source = new AudioSource(toc, (frame, _) => (uint)(frame + 1))
        { HasC2Error = supported ? read => read == 1 : null };
        var result = await new RepeatedReadRipper(source).RipAsync(new(new("D:"), toc, [1], new(0, true), output) { SaveAlbumLogs = true }, null, default);
        var track = Assert.Single(result.Tracks);
        Assert.Contains(track.Issues, issue => issue.Code == (supported ? "read-c2-suspect" : "read-c2-unavailable"));
        Assert.Equal(supported ? 3 : 2, source.Reads);
        Assert.Contains(supported ? "C2 error pointers: used for all reads; 1 block(s) flagged and reread" :
            "C2 error pointers: unavailable on this drive; normal reads were used", File.ReadAllText(result.QualityLogPath!));
    }

    [Fact]
    public async Task AShiftedReadIsAlignedToTheLastVerifiedAudio()
    {
        var toc = new DiscToc([new(1, 0, TrackKind.Audio, false)], 48);
        AudioSource? drifting = null;
        drifting = new AudioSource(toc, (frame, _) => (uint)(frame + 1 + (drifting!.Requests[^1].Lba == 15 ? 5 : 0)));
        var request = new RipRequest(new("D:"), toc, [1], new(0) { AlignReadOverlaps = true }, output);
        var result = await new RepeatedReadRipper(drifting).RipAsync(request, null, default);
        var baseline = await new RepeatedReadRipper(new AudioSource(toc, (frame, _) => (uint)(frame + 1)))
            .RipAsync(request with { Settings = new(0) }, null, default);
        Assert.Equal(baseline.Tracks[0].Sha256, result.Tracks[0].Sha256);
        Assert.Contains(result.Tracks[0].Issues, issue => issue.Code == "read-sync-adjusted");
    }

    [Theory]
    [InlineData(-6, 1)]
    [InlineData(6, 2)]
    public async Task AgreedEdgeAudioIsUsedInPlaceOfPadding(int offset, int track)
    {
        var toc = Disc();
        var source = new AudioSource(toc, (frame, _) => (uint)(frame + 100)) { SupportsEdgeRead = true };
        var result = await new RepeatedReadRipper(source).RipAsync(
            new(new("D:"), toc, [track], new(offset) { OverreadDiscEdges = true, EvictDriveCache = offset < 0 }, output), null, default);
        var saved = Assert.Single(result.Tracks);
        var bytes = await File.ReadAllBytesAsync(saved.PcmPath);
        var edge = offset < 0 ? CdWave.HeaderSize : bytes.Length - 4;
        var expected = offset < 0 ? 94u : (uint)(24 * 588 + 105);
        Assert.Equal(expected, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(edge)));
        Assert.Contains(saved.Issues, issue => issue.Code == "disc-edge-overread");
        Assert.DoesNotContain(saved.Issues, issue => issue.Code == "disc-edge-zero-padding");
        if (offset < 0)
        {
            Assert.Equal((-1, 1), source.Requests[0]);
            Assert.True(source.Requests.FindIndex(1, read => read.Lba == -1) > 1);
        }
    }

    [Fact]
    public async Task CueCanPreservePregapsAndHiddenAudioWithoutChangingTrackChecksums()
    {
        var toc = new DiscToc([new(1, 4, TrackKind.Audio, false), new(2, 20, TrackKind.Audio, false)], 40);
        static uint Sample(int frame, int _) => (uint)(frame + 1);
        var source = new AudioSource(toc, Sample)
        {
            IndexAt = lba => lba switch { < 4 => (1, 0), < 18 => (1, 1), < 20 => (2, 0), _ => (2, 1) }
        };
        using var http = new HttpClient();
        var exporter = new FfmpegAlbumExporter(new CoverArtArchive(http));
        var options = new AlbumExportOptions(null, AudioFormat.Wav, output, new Dictionary<int, string>(), null, false);
        var request = new RipRequest(new("D:"), toc, [1, 2], new(0) { DetectCueIndexes = true }, output) { IndependentTest = true };
        var result = await exporter.ExportImageAsync(options, new RepeatedReadRipper(source), request, null, default);
        var baseline = await new RepeatedReadRipper(new AudioSource(toc, Sample)).ReadPcmAsync(request, (_, write, _) =>
        {
            write(Stream.Null);
            return Task.CompletedTask;
        }, null, default);
        Assert.Equal(baseline, result.Checksums);
        var cue = await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(result.Export.Folder, "*.cue")));
        Assert.Contains("INDEX 00 00:00:00", cue);
        Assert.Contains("INDEX 01 00:00:04", cue);
        Assert.Contains("INDEX 00 00:00:18", cue);
        Assert.Contains("INDEX 01 00:00:20", cue);
        var audio = await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(result.Export.Folder, "*.wav")));
        Assert.Equal(40 * CdWave.BytesPerSector, BinaryPrimitives.ReadInt32LittleEndian(audio.AsSpan(40)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(audio.AsSpan(CdWave.HeaderSize)));
        Assert.Equal(new[] { 0, 1, 2 }, result.Export.IndependentResults.Select(track => track.TrackNumber));
    }

    [Fact]
    public async Task TransientMismatchRecoversAndIsRecorded()
    {
        var source = new AudioSource(Disc(), (position, read) => (uint)(position + (read == 1 ? 10 : 1)));
        var rip = await Rip(source, 0);
        Assert.Contains(rip.Tracks[0].Issues, issue => issue.Code == "read-retried");
        Assert.Equal(5, source.Reads);
    }

    [Fact]
    public async Task CancellingOrChangingMediaLeavesNoPublishedOutput()
    {
        using var cancel = new CancellationTokenSource();
        var cancelled = new AudioSource(Disc(), (_, _) => 1u, _ => cancel.Cancel());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Rip(cancelled, 0, cancel.Token));
        Assert.Empty(Directory.EnumerateDirectories(output));
        Assert.Contains("Output: Cancelled", await File.ReadAllTextAsync(Assert.Single(Directory.EnumerateFiles(output))));
        var changed = new AudioSource(Disc(), (_, _) => 1u) { ReplacementToc = new(Disc().Tracks, 25) };
        var error = await Assert.ThrowsAsync<CdDriveException>(() => Rip(changed, 0));
        Assert.Equal(CdDriveError.InvalidToc, error.Error);
        Assert.Empty(Directory.EnumerateDirectories(output));
        Assert.Equal(2, Directory.GetFiles(output, "*.txt").Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IndependentSessionsPublishCopyWithPerTrackEvidence(bool change)
    {
        AudioSource? source = null;
        source = new AudioSource(Disc(), (index, _) => (uint)index +
            (change && source!.Opens == 2 && index >= 12 * 588 + 32 ? 10u : 0u));
        var rip = await new RepeatedReadRipper(source).RipAsync(new(new("D:"), Disc(), [1, 2], new(6), output)
            { IndependentTest = true, DriveName = "Test optical drive", SaveAlbumLogs = true }, null, default);
        Assert.Equal(2, source.Opens);
        Assert.Equal(8, source.Reads);
        Assert.Equal(new[] { true, !change }, rip.IndependentResults.Select(track => track.Match));
        Assert.Equal(rip.Tracks.Select(track => track.Sha256), rip.IndependentResults.Select(track => track.CopySha256));
        var reopened = await RipLogReader.ReadAsync(rip.LogPath, Disc(), default);
        Assert.Equal(rip.IndependentResults.ToArray(), reopened.IndependentResults.ToArray());
        var report = await File.ReadAllTextAsync(rip.QualityLogPath!);
        Assert.Contains("Output: Completed", report);
        Assert.Equal(RippingFeatures.AccurateRip, report.Contains("AccurateRip at output: NotVerified", StringComparison.Ordinal));
        Assert.Contains(change ? "Test & Copy 02: MISMATCH" : "Test & Copy 02: Match", report);
        Assert.Contains("Drive cache is not bypassed", report);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VerificationAttemptsKeepTheBaseAndEarlierAttempt(bool legacyLog)
    {
        var rip = await Rip(new AudioSource(Disc(), (index, _) => (uint)index), 0, saveAlbumLogs: true);
        var path = rip.QualityLogPath!;
        var original = await File.ReadAllTextAsync(path);
        Assert.Equal("CDInfoWorks-rip.txt", Path.GetFileName(path));
        Assert.StartsWith("CD Info Works rip quality log (v1)", original);
        if (legacyLog)
        {
            File.Delete(path);
            path = Path.Combine(Path.GetDirectoryName(path)!, "DiscStudio-rip.txt");
            original = original.Replace("CD Info Works rip quality log (v1)", "DiscStudio rip quality log (v1)", StringComparison.Ordinal);
            await File.WriteAllTextAsync(path, original);
        }
        Assert.Equal(path, (await RipLogReader.ReadAsync(rip.LogPath, Disc(), default)).QualityLogPath);
        var track = new AccurateRipTrackResult(1, VerificationStatus.Match, 12, 0x1a, 0x2b)
            { V1Confidence = 0, V2Confidence = 12 };
        var result = new AccurateRipResult(VerificationStatus.Match, [track], DateTimeOffset.UtcNow);
        var first = RipQualityLog.WriteVerification(path, result, null, null, null);
        var second = RipQualityLog.WriteVerification(path, null, "verification-cancelled", null, null);
        Assert.StartsWith("CDInfoWorks-verification-", Path.GetFileName(first));
        Assert.NotEqual(first, second);
        Assert.Equal(original, await File.ReadAllTextAsync(path));
        Assert.Contains("v1 CRC=0000001A, v2 CRC=0000002B, confidence=12, local v1/v2 confidence=0/12", await File.ReadAllTextAsync(first));
        Assert.Contains("Reason: verification-cancelled", await File.ReadAllTextAsync(second));
        Assert.Contains("Output: Completed", await File.ReadAllTextAsync(second));
    }

#if CDINFOWORKS_ACCURATERIP
    [Fact]
    public void DiscIdAndShardUseLbaWithoutTheCddbBias()
    {
        var id = AccurateRipDiscId.FromToc(MusicBrainzFixtures.Toc());
        Assert.Equal(new AccurateRipDiscId(3, 0x1a6c9, 0x58a58, 0x2302d903), id);
        Assert.Equal("https://www.accuraterip.com/accuraterip/9/c/6/dBAR-003-0001a6c9-00058a58-2302d903.bin", id.LookupUri.AbsoluteUri);
    }

    [Fact]
    public void GoldenChecksumsIncludeAbsoluteFirstAndLastBoundaryWeights()
    {
        const int frames = 7056;
        var pcm = new byte[frames * 4];
        BinaryPrimitives.WriteUInt32LittleEndian(pcm.AsSpan(2938 * 4), 0x12345678); // excluded
        BinaryPrimitives.WriteUInt32LittleEndian(pcm.AsSpan(2939 * 4), 0xffffffff);
        BinaryPrimitives.WriteUInt32LittleEndian(pcm.AsSpan(4115 * 4), 0x80000001);
        BinaryPrimitives.WriteUInt32LittleEndian(pcm.AsSpan(4116 * 4), 0x12345678); // excluded
        var path = Path.Combine(output, "boundary.wav");
        File.WriteAllBytes(path, [.. CdWave.Header(pcm.Length), .. pcm]);
        var track = new TrackReadResult(1, path, Convert.ToHexString(SHA256.HashData(pcm)), frames, []);
        // Low limbs sum to 0x498; high limbs are 2939 and 2058.
        Assert.Equal(new AccurateRipChecksums(0x498, 0x181d), AccurateRipVerifier.Compute(track, frames, true, true, default));
    }

    [Theory]
    [InlineData("match", VerificationStatus.Match)]
    [InlineData("mismatch", VerificationStatus.Mismatch)]
    [InlineData("missing", VerificationStatus.NotFound)]
    [InlineData("malformed", VerificationStatus.Unavailable)]
    [InlineData("wrong-disc", VerificationStatus.Unavailable)]
    [InlineData("network", VerificationStatus.Unavailable)]
    [InlineData("offset-unknown", VerificationStatus.NotVerified)]
    public async Task VerifiesRippedWavAgainstDatabaseFixture(string scenario, VerificationStatus expected)
    {
        var source = new AudioSource(Disc(), (index, _) => 0x80000000u + (uint)index);
        var rip = await Rip(source, scenario == "offset-unknown" ? null : 0);
        var id = AccurateRipDiscId.FromToc(Disc());
        var record = new byte[31];
        record[0] = 2;
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(1), id.OffsetSum);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(5), id.WeightedSum);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(9), id.CddbId);
        record[13] = 4;
        record[22] = 7;
        // Independently calculated with 1-based absolute weighted indices and UInt32 wraparound.
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(14), scenario == "mismatch" ? 1u : 0x4be5eef2u);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(23), 0x54d57684u);
        if (scenario == "wrong-disc") record[1] ^= 1;
        using var handler = new StubHttp(request =>
        {
            Assert.Equal(id.LookupUri, request.RequestUri);
            if (scenario == "network") throw new HttpRequestException("DNS unavailable");
            return new HttpResponseMessage(scenario == "missing" ? HttpStatusCode.NotFound : HttpStatusCode.OK)
            { Content = new ByteArrayContent(scenario == "malformed" ? record[..^1] : record) };
        });
        using var client = new HttpClient(handler);
        var result = await new AccurateRipVerifier(client, TestAgent.Value).VerifyAsync(Disc(), rip, default);
        Assert.Equal(expected, result.Status);
        Assert.Equal(scenario == "offset-unknown" ? 0 : 1, handler.Calls);
        Assert.All(handler.UserAgents, ua => Assert.Equal(TestAgent.Value, ua));
        if (scenario == "match") Assert.Equal(new int?[] { 4, 7 }, result.Tracks.Select(t => t.Confidence));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(-6)]
    public async Task ApplyingOffsetToSavedWavsMatchesRippingWithCorrection(int offset)
    {
        static uint Sample(int index, int _) => 0x80000000u + (uint)index;
        var original = await Rip(new AudioSource(Disc(), Sample), null);
        var corrected = await Rip(new AudioSource(Disc(), Sample), offset);
        var loaded = await RipLogReader.ReadAsync(original.LogPath, Disc(), default);
        Assert.Null(loaded.AppliedReadOffsetSamples);
        using var handler = new StubHttp(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var client = new HttpClient(handler);
        var verifier = new AccurateRipVerifier(client, TestAgent.Value);
        var verifySaved = await verifier.VerifyAsync(Disc(), loaded with { VerificationReadOffsetSamples = offset }, default);
        // Changing the input does not double-correct a WAV with an already-applied offset.
        var verifyCorrected = await verifier.VerifyAsync(Disc(), corrected with { VerificationReadOffsetSamples = -offset }, default);
        Assert.Equal(VerificationStatus.NotFound, verifySaved.Status);
        Assert.All(verifySaved.Tracks, track => Assert.NotNull(track.CrcV2));
        Assert.Equal(verifyCorrected.Tracks.ToArray(), verifySaved.Tracks.ToArray());
        Assert.Equal(original.Tracks.Select(t => t.Sha256), (await RipLogReader.ReadAsync(original.LogPath, Disc(), default)).Tracks.Select(t => t.Sha256));
    }
#endif

    [Fact]
    public async Task SavedRipMustMatchCurrentTocAndUnchangedPcm()
    {
        var rip = await Rip(new AudioSource(Disc(), (i, _) => (uint)i), null);
        var different = new DiscToc([new(1, 0, TrackKind.Audio, false), new(2, 13, TrackKind.Audio, false)], 24);
        await Assert.ThrowsAsync<InvalidDataException>(() => RipLogReader.ReadAsync(rip.LogPath, different, default));
        var loaded = await RipLogReader.ReadAsync(rip.LogPath, Disc(), default);
        using (var stream = File.OpenWrite(loaded.Tracks[0].PcmPath))
        {
            stream.Position = 44;
            stream.WriteByte(1);
        }
        Assert.Throws<InvalidDataException>(() =>
        {
            using var pcm = CdWave.OpenChecked(loaded.Tracks[0], checked((int)loaded.Tracks[0].Samples), default);
        });
#if CDINFOWORKS_ACCURATERIP
        using var handler = new StubHttp(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidDataException>(() => new AccurateRipVerifier(client, TestAgent.Value).VerifyAsync(Disc(),
            loaded with { VerificationReadOffsetSamples = 6 }, default));
        Assert.Equal(0, handler.Calls);
#endif
    }

    public void Dispose() => Directory.Delete(output, recursive: true);
}

internal static class TestAgent
{
    public const string Value = "CDInfoWorks/9.9.9 (https://cdinfo-master.com/contact/)";
}

internal sealed class StubHttp(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
{
    public int Calls { get; private set; }
    public List<string> UserAgents { get; } = [];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Calls++;
        UserAgents.Add(request.Headers.UserAgent.ToString());
        Assert.Equal(HttpMethod.Get, request.Method);
        return Task.FromResult(reply(request));
    }
}

public sealed class ApplicationUserAgentTests
{
    [Fact]
    public void NamesTheApplicationVersionAndContact() =>
        Assert.Equal("CDInfoWorks/1.0.0 (https://cdinfo-master.com/contact/)",
            CDInfoWorks.Infrastructure.Networking.ApplicationUserAgent.Create("1.0.0"));
}
