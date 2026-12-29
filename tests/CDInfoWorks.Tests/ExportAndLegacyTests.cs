using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Encoding;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Domain.Ripping;
using CDInfoWorks.Infrastructure.Exporting;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Ripping;

namespace CDInfoWorks.Tests;

public sealed class ExportAndLegacyTests
{
    [Fact]
    public async Task RemovingConfirmedFfmpegCopiesIsLimitedToTheAppDataCachePaths()
    {
        if (!OperatingSystem.IsWindows()) return; // FFmpeg is only downloaded on Windows.
        var directory = Directory.CreateTempSubdirectory("cdinfoworks-ffmpeg-remove-");
        try
        {
            var tools = Path.Combine(directory.FullName, "tools");
            var cache = Path.Combine(directory.FullName, "current");
            var legacyCache = Path.Combine(directory.FullName, "legacy");
            using var http = new HttpClient();
            var setup = new FfmpegSetup(http, tools, cache, legacyCache);
            var current = setup.GetPath(useLocalAppData: true);
            var legacy = new FfmpegSetup(http, tools, legacyCache).GetPath(useLocalAppData: true);
            var portable = setup.GetPath(useLocalAppData: false);
            var custom = Path.Combine(directory.FullName, "ffmpeg.exe");
            foreach (var path in new[] { current, legacy, portable, custom })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "fixture");
            }

            var confirmed = setup.FindLocalAppDataExecutables();
            Assert.Equal([current, legacy], confirmed);
            Assert.True(await setup.RemoveLocalAppDataExecutablesAsync([current, portable, custom]));
            Assert.False(File.Exists(current));
            Assert.True(File.Exists(legacy));
            Assert.True(await setup.RemoveLocalAppDataExecutablesAsync(confirmed));
            Assert.Empty(setup.FindLocalAppDataExecutables());
            Assert.True(File.Exists(portable));
            Assert.True(File.Exists(custom));
        }
        finally { directory.Delete(recursive: true); }
    }

#if CDINFOWORKS_ACCURATERIP
    [Fact]
    public async Task DriveOffsetLookupUsesHardwareIdentityAndRejectsAmbiguousRows()
    {
        var bytes = new byte[69 * 3];
        void Add(int index, string name, short offset)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(index * 69), offset);
            Encoding.ASCII.GetBytes(name).CopyTo(bytes, index * 69 + 2);
        }
        Add(0, "Vendor - Tested drive", -12);
        Add(1, "Vendor - Other drive", 4);
        Add(2, "Vendor - Other drive", 7);
        using var handler = new StubHttp(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        using var client = new HttpClient(handler);
        var lookup = new DriveOffsetLookup(client, TestAgent.Value);
        Assert.Equal(6, await lookup.FindAsync(new(new("F:"), "F:", "HL-DT-ST", "DVDRAM GP68N"), default));
        Assert.Equal(0, handler.Calls);
        Assert.Equal(-12, await lookup.FindAsync(new(new("D:"), "D:", "Vendor", "Tested drive"), default));
        Assert.Null(await lookup.FindAsync(new(new("F:"), "F:", "Vendor", "Other drive"), default));
        Assert.Equal(1, handler.Calls);
        Assert.Equal(TestAgent.Value, Assert.Single(handler.UserAgents));
    }
#endif

    [Theory]
    [InlineData(932)]
    [InlineData(1200)]
    public async Task PlayerIniUsesDiscIdAndTrackCountAndKeepsJapanese(int encoding)
    {
        var dir = Directory.CreateTempSubdirectory("cdinfoworks-ini-");
        var path = Path.Combine(dir.FullName, "cdplayer.ini");
        try
        {
            var codec = encoding == 1200 ? Encoding.Unicode : CodePagesEncodingProvider.Instance.GetEncoding(932)!;
            var toc = MusicBrainzFixtures.Toc();
            Assert.Equal("B3B4D", CdPlayerIni.PackedMsfSum(toc));
            await File.WriteAllTextAsync(path, "[123]\r\nTitle=無関係\r\nNumTracks=3\r\n" +
                "[B3B4D]\r\nEntryType=1\r\nArtist=田村ゆかり\r\nTitle=秘密の扉から会いにきて\r\nNumTracks=3\r\n0=第一曲\r\n2=第三曲\r\n", codec);
            var match = await CdPlayerIni.FindAsync(path, toc, null, default);
            Assert.NotNull(match);
            Assert.Equal("秘密の扉から会いにきて", match.Fields[new(MetadataField.AlbumTitle)]);
            Assert.Equal("第三曲", match.Fields[new(MetadataField.TrackTitle, 3)]);
            var otherCount = new DiscToc([new(1, 0, TrackKind.Audio, false)], 54681);
            Assert.Null(await CdPlayerIni.FindAsync(path, otherCount, "B3B4D", default));
        }
        finally { File.Delete(path); dir.Delete(); }
    }

    [Fact]
    public async Task CoverArchiveFollowsKnownArchiveRedirectAndChecksImageType()
    {
        var jpeg = new byte[] { 0xff, 0xd8, 0xff, 0xe0 };
        var id = Guid.Parse(MusicBrainzFixtures.Release1);
        using var handler = new StubHttp(request =>
        {
            if (request.RequestUri!.Host == "coverartarchive.org")
            {
                Assert.Equal($"/release/{id:D}/front-500", request.RequestUri.AbsolutePath);
                return new HttpResponseMessage(HttpStatusCode.TemporaryRedirect)
                { Headers = { Location = new Uri("http://archive.org/download/test/front.jpg") } };
            }
            Assert.Equal("https://archive.org/download/test/front.jpg", request.RequestUri.AbsoluteUri);
            return new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent(jpeg) { Headers = { ContentType = new MediaTypeHeaderValue("image/jpeg") } } };
        });
        using var client = new HttpClient(handler);
        var archive = new CoverArtArchive(client);
        var result = await archive.GetFrontAsync(id, default);
        Assert.NotNull(result);
        Assert.Equal(".jpg", result.Extension);
        Assert.Same(result, await archive.GetFrontAsync(id, default));
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task CoverArchiveDoesNotFollowUnrelatedHosts()
    {
        using var handler = new StubHttp(_ => new HttpResponseMessage(HttpStatusCode.TemporaryRedirect)
        { Headers = { Location = new Uri("https://example.invalid/image.jpg") } });
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidDataException>(() => new CoverArtArchive(http).GetFrontAsync(Guid.Empty, default));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task MissingThumbnailFallsBackToOriginalAndMissingCoverIsNormal()
    {
        var requests = new List<string>();
        using var handler = new StubHttp(request =>
        {
            requests.Add(request.RequestUri!.Segments[^1]);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var http = new HttpClient(handler);
        Assert.Null(await new CoverArtArchive(http).GetFrontAsync(Guid.Empty, default));
        Assert.Equal(new[] { "front-500", "front" }, requests);
    }

    private static RipResult Rip(params int[] tracks) => new(RipStatus.Completed,
        [.. tracks.Select(n => new TrackReadResult(n, $"Track{n:00}.wav", "", 1, []))], "rip.json");

    [Fact]
    public void TemplatesUseLocalizedTagsAndNumericPadding()
    {
        var candidate = new MetadataCandidate(Guid.NewGuid(), new(MetadataProviderIds.MusicBrainz, MusicBrainzFixtures.Release1,
            null, DateTimeOffset.UtcNow), ImmutableDictionary<FieldKey, string>.Empty
            .Add(new(MetadataField.AlbumTitle), "アルバム/特別版")
            .Add(new(MetadataField.AlbumArtist), "田村ゆかり")
            .Add(new(MetadataField.ReleaseDate), "2014-02-05")
            .Add(new(MetadataField.TrackTitle, 2), "レリーフのひとかけら"));
        Assert.Equal(Path.Combine("田村ゆかり", "2014 - アルバム_特別版", "FLAC"),
            ExportNaming.AlbumPath("{albumartist}/{year} - {album}/{format}", candidate, AudioFormat.Flac, 3));
        Assert.Equal("01-002 レリーフのひとかけら",
            ExportNaming.TrackName("{disc:00}-{track:000} {title}", candidate, AudioFormat.Flac, 2, 3));
        Assert.Equal("_CON.txt", ExportNaming.TrackName("CON.txt", null, AudioFormat.Flac, 2, 3));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("/absolute")]
    [InlineData(@"C:\absolute")]
    [InlineData("Album/{track}")]
    [InlineData("Album/{year:00}")]
    public void FolderTemplatesRejectTraversalAndUnsupportedFields(string template) =>
        Assert.Throws<AlbumExportException>(() => ExportNaming.AlbumPath(template, null, AudioFormat.Flac, 1));

    [Fact]
    public void FullWidthNamingUsesTheConfiguredReplacementsAndKeepsFolderHierarchy()
    {
        const string title = """A/B:C?D*E\F"G<H>I|J""";
        const string converted = "A／B，C？D＊E＼F” G＜H＞I｜J";
        var selections = new Dictionary<FieldKey, FieldSelection>
        {
            [new(MetadataField.TrackTitle, 2)] = new(title, ValueOrigin.User, null),
            [new(MetadataField.AlbumTitle)] = new(title, ValueOrigin.User, null)
        };
        Assert.Equal("02 A_B_C_D_E_F_G_H_I_J",
            ExportNaming.TrackName("{track:00} {title}", null, AudioFormat.Flac, 2, 2, selections));
        Assert.Equal("02 " + converted,
            ExportNaming.TrackName("{track:00} {title}", null, AudioFormat.Flac, 2, 2, selections, useFullWidthCharacters: true));
        Assert.Equal(Path.Combine("2026", converted),
            ExportNaming.AlbumPath("2026/{album}", null, AudioFormat.Flac, 2, selections, useFullWidthCharacters: true));
        Assert.Throws<AlbumExportException>(() =>
            ExportNaming.AlbumPath("../{album}", null, AudioFormat.Flac, 2, selections, useFullWidthCharacters: true));

        var names = new Dictionary<int, string> { [1] = title, [2] = converted };
        Assert.Equal(converted + ".flac", FfmpegAlbumExporter.PlanNames([1],
            new Dictionary<int, string> { [1] = title }, ".flac", useFullWidthCharacters: true)[1]);
        Assert.Throws<AlbumExportException>(() => FfmpegAlbumExporter.PlanNames([1, 2], names, ".flac", useFullWidthCharacters: true));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("CON.txt")]
    [InlineData("bad/name")]
    [InlineData("?")]
    [InlineData("a.")]
    public void InvalidNamesAreRejectedBeforeEncoding(string invalid)
    {
        var names = new Dictionary<int, string> { [1] = invalid };
        var error = Assert.Throws<AlbumExportException>(() => FfmpegAlbumExporter.PlanNames(Rip(1), names, ".flac"));
        Assert.Equal(ExportError.InvalidFilename, error.Error);
    }

    [Fact]
    public void FileNamesCollideCaseInsensitively()
    {
        var names = new Dictionary<int, string> { [1] = "Song", [2] = "song" };
        Assert.Throws<AlbumExportException>(() => FfmpegAlbumExporter.PlanNames(Rip(1, 2), names, ".flac"));
    }

    [Theory]
    [InlineData(AudioFormat.Flac, "flac", ".flac", "flac")]
    [InlineData(AudioFormat.Alac, "alac", ".m4a", "ipod")]
    [InlineData(AudioFormat.LameMp3, "libmp3lame", ".mp3", "mp3")]
    [InlineData(AudioFormat.Aac, "aac", ".m4a", "ipod")]
    public void CommandsPinEncoderAndAttachCoverAndSelectedJapaneseTags(AudioFormat format, string codec, string extension, string muxer)
    {
        var title = new FieldKey(MetadataField.TrackTitle, 1);
        var genre = new FieldKey(MetadataField.Genre);
        var candidate = new MetadataCandidate(Guid.NewGuid(), new(MetadataProviderIds.MusicBrainz, MusicBrainzFixtures.Release1,
            null, DateTimeOffset.UtcNow), ImmutableDictionary<FieldKey, string>.Empty.Add(title, "曲名=テスト").Add(genre, "Anime; J-Pop"));
        var metadata = ConfirmedMetadata.Confirm(new([candidate], ImmutableDictionary<FieldKey, FieldSelection>.Empty.Add(title,
            new("曲名=テスト", ValueOrigin.Provider, candidate.Id)).Add(genre,
            new("Anime; J-Pop", ValueOrigin.Provider, candidate.Id))), true, DateTimeOffset.UtcNow);
        var request = new AlbumExportRequest(Rip(1), metadata, format, ".", new Dictionary<int, string> { [1] = "曲名" }, null, true);
        Assert.Equal((codec, extension, muxer), FfmpegAlbumExporter.Format(format));
        var target = Assert.Single(FfmpegAlbumExporter.PlanNames(request.Rip, request.FileNames, extension)).Value;
        Assert.Equal("曲名" + extension, target);
        var args = FfmpegAlbumExporter.BuildArguments(request, request.Rip.Tracks[0], target, "cover.jpg", codec, muxer);
        Assert.Contains("attached_pic", args);
        Assert.Contains("title=曲名=テスト", args);
        Assert.Contains("genre=アニメ、Jポップ", args);
        Assert.Contains("genre=Anime; J-Pop", FfmpegAlbumExporter.BuildArguments(
            request with { JapaneseGenres = false }, request.Rip.Tracks[0], target, "cover.jpg", codec, muxer));
        Assert.Contains("-n", args);
        Assert.Equal(muxer, args[^2]);
    }

    [Theory]
    [InlineData(AudioFormat.LameMp3, true, "-q:a", "3")]
    [InlineData(AudioFormat.LameMp3, false, "-b:a", "256k")]
    [InlineData(AudioFormat.Aac, true, "-q:a", "4")]
    [InlineData(AudioFormat.Aac, false, "-b:a", "128k")]
    [InlineData(AudioFormat.Flac, false, "-compression_level", "12")]
    public void ConfiguredRateUsesOnlyTheSelectedMode(AudioFormat format, bool vbr, string option, string value)
    {
        var request = new AlbumExportRequest(Rip(1), null, format, ".", new Dictionary<int, string> { [1] = "Test" }, null, false)
        {
            Encoding = new() { Mp3Vbr = vbr, Mp3Bitrate = 256, Mp3Quality = 3, AacVbr = vbr, AacBitrate = 128, AacQuality = 4, FlacCompression = 12 }
        };
        var (codec, extension, muxer) = FfmpegAlbumExporter.Format(format);
        var args = FfmpegAlbumExporter.BuildArguments(request, request.Rip.Tracks[0], "Test" + extension, null, codec, muxer).ToList();
        Assert.Equal(value, args[args.IndexOf(option) + 1]);
        Assert.DoesNotContain(vbr ? "-b:a" : "-q:a", args);
    }

    [Theory]
    [InlineData(96)]
    [InlineData(192)]
    [InlineData(320)]
    public void WindowsMediaOutputUsesConfiguredBitrateAndDefersCoverToNativeTags(int bitrate)
    {
        var request = new AlbumExportRequest(Rip(1), null, AudioFormat.Wma, ".", new Dictionary<int, string> { [1] = "Test" }, null, true)
        {
            Encoding = new() { WmaBitrate = bitrate }
        };
        Assert.Equal(("wmav2", ".wma", "asf"), FfmpegAlbumExporter.Format(request.Format));
        var args = FfmpegAlbumExporter.BuildArguments(request, request.Rip.Tracks[0], "Test.wma", "cover.jpg", "wmav2", "asf");
        Assert.Contains($"{bitrate}k", args);
        Assert.DoesNotContain("attached_pic", args);
        Assert.Equal("asf", args[^2]);
    }

    [Fact]
    public async Task PrefersTheSelectedFfmpegLocationAndReusesAnExistingCopy()
    {
        var root = Directory.CreateTempSubdirectory("cdinfoworks-ffmpeg-");
        try
        {
            var tools = Path.Combine(root.FullName, "tools");
            var cache = Path.Combine(root.FullName, "local", "encoders");
            using var handler = new StubHttp(_ => throw new InvalidOperationException("An existing copy must be reused."));
            using var http = new HttpClient(handler);
            var setup = new FfmpegSetup(http, tools, cache);
            var portable = setup.GetPath(false);
            var local = setup.GetPath(true);
            Assert.Equal(Path.Combine(tools, "ffmpeg.exe"), portable);
            Assert.StartsWith(cache + Path.DirectorySeparatorChar, local);
            Directory.CreateDirectory(Path.GetDirectoryName(local)!);
            await File.WriteAllTextAsync(local, "existing local encoder");
            var exporter = new FfmpegAlbumExporter(new CoverArtArchive(http), setup);
            Assert.Equal(FfmpegAlbumExporter.FindEncoder(null) ?? local, exporter.AutomaticEncoder(false));
            Directory.CreateDirectory(tools);
            await File.WriteAllTextAsync(portable, "existing portable encoder");
            Assert.Equal(portable, exporter.AutomaticEncoder(false));
            Assert.Equal(local, exporter.AutomaticEncoder(true));
            Assert.Equal(portable, await setup.EnsureAsync(false, default));
            Assert.Equal(local, await setup.EnsureAsync(true, default));
            Assert.Equal(0, handler.Calls);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task InvalidFfmpegDownloadsReportProgressAndLeaveNoPartialInstall(bool useLocalAppData, bool knownLength)
    {
        var root = Directory.CreateTempSubdirectory("cdinfoworks-ffmpeg-");
        try
        {
            var tools = Path.Combine(root.FullName, "tools");
            var cache = Path.Combine(root.FullName, "local", "encoders");
            Directory.CreateDirectory(tools);
            var helper = Path.Combine(tools, "LameDllHost-x64.exe");
            await File.WriteAllTextAsync(helper, "helper remains");
            var bytes = "unexpected archive"u8.ToArray();
            using var handler = new StubHttp(request => new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request, Content = knownLength
                    ? new ByteArrayContent(bytes)
                    : new StreamContent(new NonSeekableStream(bytes))
            });
            using var http = new HttpClient(handler);
            var setup = new FfmpegSetup(http, tools, cache);
            var updates = new List<FfmpegSetupProgress>();
            var error = await Assert.ThrowsAsync<AlbumExportException>(() =>
                setup.EnsureAsync(useLocalAppData, default, new SetupProgress(updates.Add)));
            Assert.Equal(ExportError.FfmpegDownloadFailed, error.Error);
            Assert.Equal(1, handler.Calls);
            long? length = knownLength ? bytes.Length : null;
            Assert.Equal(new(FfmpegSetupStage.Downloading, 0, length), updates[0]);
            Assert.Equal(new(FfmpegSetupStage.Downloading, bytes.Length, length), updates[^2]);
            Assert.Equal(FfmpegSetupStage.Verifying, updates[^1].Stage);
            Assert.False(File.Exists(setup.GetPath(useLocalAppData)));
            Assert.False(File.Exists(setup.GetPath(!useLocalAppData)));
            Assert.Empty(Directory.GetDirectories(root.FullName, "*.partial", SearchOption.AllDirectories));
            Assert.Equal("helper remains", await File.ReadAllTextAsync(helper));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task CancellingFfmpegDownloadLeavesNoPartialInstall()
    {
        var root = Directory.CreateTempSubdirectory("cdinfoworks-ffmpeg-");
        try
        {
            using var cancellation = new CancellationTokenSource();
            using var handler = new StubHttp(request => new HttpResponseMessage(HttpStatusCode.OK)
                { RequestMessage = request, Content = new StringContent("cancel after headers") });
            using var http = new HttpClient(handler);
            var setup = new FfmpegSetup(http, root.FullName, Path.Combine(root.FullName, "cache"));
            var progress = new SetupProgress(_ => cancellation.Cancel());

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => setup.EnsureAsync(false, cancellation.Token, progress));

            Assert.False(File.Exists(setup.GetPath(false)));
            Assert.Empty(Directory.EnumerateFileSystemEntries(root.FullName));
        }
        finally { root.Delete(recursive: true); }
    }

    private sealed class SetupProgress(Action<FfmpegSetupProgress> report) : IProgress<FfmpegSetupProgress>
    {
        public void Report(FfmpegSetupProgress value) => report(value);
    }

    private sealed class NonSeekableStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}
