using System.Net;
using System.Text;
using CDInfoWorks.Desktop.Settings;
using CDInfoWorks.Desktop.ViewModels;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Metadata;

namespace CDInfoWorks.Tests;

public sealed class FreedbSubmissionTests
{
    // The TOC of freedb 日本語 misc/730a0209 (offsets and disc length as the server lists them).
    private static readonly int[] Offsets = [150, 26248, 46004, 64971, 91022, 110809, 129965, 156091, 182200];
    private static DiscToc Toc() => new(Offsets.Select((offset, index) => new TocTrack(index + 1, offset - 150, TrackKind.Audio, false))
        .ToArray(), 2564 * 75 - 150);

    private static Dictionary<FieldKey, string> Values() => new()
    {
        [new(MetadataField.AlbumTitle)] = "アルバム",
        [new(MetadataField.AlbumArtist)] = "歌手",
        [new(MetadataField.ReleaseDate)] = "2022-03-09",
        [new(MetadataField.Genre)] = "Game",
        [new(MetadataField.TrackTitle, 1)] = "一曲目",
        [new(MetadataField.TrackTitle, 2)] = "二曲目\t(TV)",
        [new(MetadataField.TrackTitle, 9)] = "Back\\slash\u0007",
    };

    private static string[] Lines(string body)
    {
        Assert.DoesNotContain('\r', body);
        Assert.EndsWith("\n", body);
        return body[..^1].Split('\n');
    }

    [Fact]
    public void BuildsTheXmcdTextTheServerExpects()
    {
        var toc = Toc();
        Assert.Equal("730a0209", DiscIdentifiers.Freedb(toc));
        var lines = Lines(FreedbJapaneseSubmitter.BuildXmcd(toc, Values(), 6, "1.1.0"));
        var expected = new[] { "# xmcd", "#", "# Track frame offsets:" }
            .Concat(Offsets.Select(offset => "#\t" + offset))
            .Concat([
                "#", "# Disc length: 2564 seconds", "#", "# Revision: 6", "# Submitted via: CDInfoWorks 1.1.0", "#",
                "DISCID=730a0209", "DTITLE=歌手 / アルバム", "DYEAR=2022", "DGENRE=Game",
                "TTITLE0=一曲目", "TTITLE1=二曲目 (TV)", "TTITLE2=", "TTITLE3=", "TTITLE4=", "TTITLE5=", "TTITLE6=", "TTITLE7=",
                "TTITLE8=Back\\\\slash", "EXTD="
            ])
            .Concat(Enumerable.Range(0, 9).Select(index => $"EXTT{index}="))
            .Append("PLAYORDER=");
        Assert.Equal(expected, lines);
    }

    [Fact]
    public void SplitsLongValuesAcrossRepeatedKeysWithoutBreakingCharactersOrEscapes()
    {
        var title = string.Concat(Enumerable.Repeat("あ\\😀", 120)); // 3 + 2 (escaped) + 4 bytes each.
        var values = new Dictionary<FieldKey, string>
        {
            [new(MetadataField.AlbumTitle)] = "A", [new(MetadataField.TrackTitle, 1)] = title
        };
        var lines = Lines(FreedbJapaneseSubmitter.BuildXmcd(Toc(), values, 0, "1.1.0"));
        Assert.All(lines, line => Assert.True(Encoding.UTF8.GetByteCount(line) + 1 <= FreedbJapaneseSubmitter.MaximumLineBytes, line));
        var parts = lines.Where(line => line.StartsWith("TTITLE0=", StringComparison.Ordinal)).Select(line => line[8..]).ToArray();
        Assert.True(parts.Length >= 5);
        Assert.All(parts, part => Assert.False(part.EndsWith('\\') && !part.EndsWith("\\\\", StringComparison.Ordinal)));
        Assert.Equal(title.Replace("\\", "\\\\"), string.Concat(parts));
        Assert.Contains("# Revision: 0", lines);
    }

    [Fact]
    public void CompilationsUseVariousArtistsAndArtistSlashTitle()
    {
        var values = new Dictionary<FieldKey, string>
        {
            [new(MetadataField.AlbumTitle)] = "Best",
            [new(MetadataField.TrackTitle, 1)] = "Song A", [new(MetadataField.TrackArtist, 1)] = "Artist A",
            [new(MetadataField.TrackTitle, 2)] = "Song B", [new(MetadataField.TrackArtist, 2)] = "Artist B",
            [new(MetadataField.TrackTitle, 3)] = "Song C",
        };
        var lines = Lines(FreedbJapaneseSubmitter.BuildXmcd(Toc(), values, 0, "1.1.0"));
        Assert.Contains("DTITLE=Various Artists / Best", lines);
        Assert.Contains("TTITLE0=Artist A / Song A", lines);
        Assert.Contains("TTITLE1=Artist B / Song B", lines);
        Assert.Contains("TTITLE2=Song C", lines);

        values[new(MetadataField.AlbumArtist)] = "Artist A";
        lines = Lines(FreedbJapaneseSubmitter.BuildXmcd(Toc(), values, 0, "1.1.0"));
        Assert.Contains("DTITLE=Artist A / Best", lines);
        Assert.Contains("TTITLE0=Song A", lines);
        Assert.Contains("TTITLE1=Artist B / Song B", lines);
    }

    [Fact]
    public void RejectsTocsAndInputsFreedbCannotAccept()
    {
        var enhanced = new DiscToc([new(1, 0, TrackKind.Audio, false), new(2, 5000, TrackKind.Data, false)], 9000);
        Assert.False(FreedbJapaneseSubmitter.CanSubmit(enhanced));
        Assert.Throws<NotSupportedException>(() => FreedbJapaneseSubmitter.BuildXmcd(enhanced, Values(), 0, "1.1.0"));
        Assert.Equal(11, FreedbJapaneseSubmitter.Categories.Count);
        Assert.True(FreedbJapaneseSubmitter.IsCategory("soundtrack"));
        Assert.False(FreedbJapaneseSubmitter.IsCategory("Misc"));
        Assert.True(FreedbJapaneseSubmitter.IsValidEmail("someone@example.com"));
        Assert.False(FreedbJapaneseSubmitter.IsValidEmail(""));
        Assert.False(FreedbJapaneseSubmitter.IsValidEmail("someone@example.com\r\nX-Evil: 1"));
        Assert.False(FreedbJapaneseSubmitter.IsValidEmail("名前@example.com"));
    }

    [Theory]
    [InlineData("200 OK, submission has been sent.[misc]\n", true, 200)]
    [InlineData("500 Missing required header information.\r\n", false, 500)]
    [InlineData("501 Invalid header: Discid\n", false, 501)]
    [InlineData("<html>Internal error</html>", false, null)]
    [InlineData("", false, null)]
    public void ParsesTheSubmitResponse(string text, bool success, int? status)
    {
        var result = FreedbJapaneseSubmitter.ParseResponse(text);
        Assert.Equal(success, result.Success);
        Assert.Equal(status, result.Status);
        Assert.Equal(text.Trim(), result.Message);
    }

    [Fact]
    public async Task ReadsTheCurrentRevisionThenPostsTheXmcdWithFreedbHeaders()
    {
        const string entry = "210 misc 730a0209 CD database entry follows (until terminating `.')\n# xmcd\n#\n# Revision: 5\n" +
            "# Submitted via: fre:ac v1.1.7\n#\nDISCID=730a0209\nDTITLE=旧 / 旧\nEXTD=YEAR: 2022\\nnote\nEXTT1=extra\n.\n";
        var handler = new RecordingHttp(request => request.Method == HttpMethod.Get
            ? Text(request.RequestUri!.Query.Contains("cmd=cddb+read+misc+730a0209&", StringComparison.Ordinal) ? entry : "500 unexpected\n")
            : Text("200 OK, submission has been sent.[misc]\n"));
        using var http = new HttpClient(handler);
        var submitter = new FreedbJapaneseSubmitter(http, "1.1.0");

        var submission = await submitter.PrepareAsync(Toc(), Values(), "misc", default);
        Assert.Equal(6, submission.Revision);
        Assert.Equal(5, submission.Existing!.Revision);
        var lines = Lines(submission.Body);
        Assert.Contains("# Revision: 6", lines);
        Assert.Contains("EXTD=YEAR: 2022\\nnote", lines);
        Assert.Contains("EXTT1=extra", lines);

        var result = await submitter.SubmitAsync(submission, "someone@example.com", FreedbSubmitMode.Test, default);
        Assert.True(result.Success);
        Assert.Equal(200, result.Status);
        var post = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Post);
        Assert.Equal(FreedbJapaneseSubmitter.SubmitUri, post.Uri);
        Assert.Equal("misc", post.Headers["Category"]);
        Assert.Equal("730a0209", post.Headers["Discid"]);
        Assert.Equal("someone@example.com", post.Headers["User-Email"]);
        Assert.Equal("test", post.Headers["Submit-Mode"]);
        Assert.Equal("UTF-8", post.Headers["Charset"]);
        Assert.StartsWith("CDInfoWorks/1.1.0", post.Headers["User-Agent"]);
        Assert.Contains("CDInfoWorks", post.Headers["X-Cddbd-Note"]);
        Assert.Equal("text/plain; charset=UTF-8", post.Headers["Content-Type"]);
        Assert.Equal(submission.Body, post.Body);
        var read = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Get);
        Assert.Contains("&hello=anonymous+localhost+CDInfoWorks+1.1.0&proto=6", read.Uri.Query);

        await submitter.SubmitAsync(submission, "someone@example.com", FreedbSubmitMode.Submit, default);
        Assert.Equal("submit", handler.Requests[^1].Headers["Submit-Mode"]);
        await Assert.ThrowsAsync<ArgumentException>(() => submitter.SubmitAsync(submission, "", FreedbSubmitMode.Test, default));
    }

    [Fact]
    public async Task NewEntriesStartAtRevisionZeroAndRejectionsAreReturnedAsText()
    {
        var handler = new RecordingHttp(request => request.Method == HttpMethod.Get
            ? Text("401 misc 730a0209 No such CD entry in database.\n")
            : new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("500 Invalid DTITLE.\n") });
        using var http = new HttpClient(handler);
        var submitter = new FreedbJapaneseSubmitter(http, "1.1.0");
        var submission = await submitter.PrepareAsync(Toc(), Values(), "rock", default);
        Assert.Null(submission.Existing);
        Assert.Equal(0, submission.Revision);
        Assert.Contains("# Revision: 0", Lines(submission.Body));
        var result = await submitter.SubmitAsync(submission, "someone@example.com", FreedbSubmitMode.Test, default);
        Assert.False(result.Success);
        Assert.Equal(500, result.Status);
        Assert.Equal("500 Invalid DTITLE.", result.Message);
    }

    [Fact]
    public async Task FindsOnlyCategoriesHoldingTheSameDiscId()
    {
        var handler = new RecordingHttp(_ => Text("211 close matches\nrock 730a0208 Other\nmisc 730a0209 Same\nsoundtrack 730a0209 Same\n.\n"));
        using var http = new HttpClient(handler);
        Assert.Equal(["misc", "soundtrack"], await new FreedbJapaneseSubmitter(http, "1.1.0").FindCategoriesAsync(Toc(), default));
    }

    [Fact]
    public async Task OversizedResponsesAreRejected()
    {
        var handler = new RecordingHttp(request => request.Method == HttpMethod.Get
            ? Text("401 none\n") : Text("200 " + new string('x', 64 * 1024)));
        using var http = new HttpClient(handler);
        var submitter = new FreedbJapaneseSubmitter(http, "1.1.0");
        var submission = await submitter.PrepareAsync(Toc(), Values(), "misc", default);
        await Assert.ThrowsAsync<InvalidDataException>(() => submitter.SubmitAsync(submission, "a@example.com", FreedbSubmitMode.Test, default));
    }

    [Fact]
    public void SubmitEmailIsKeptWhenSettingsAreSaved()
    {
        var folder = Directory.CreateTempSubdirectory("cdinfoworks-freedb-");
        try
        {
            var store = new DesktopSettingsStore(Path.Combine(folder.FullName, "settings.json"));
            store.Save(new DesktopSettings { OutputDirectory = folder.FullName, FreedbSubmitEmail = "someone@example.com" });
            var model = new MainWindowViewModel();
            model.ApplySettings(store.Load());
            Assert.Equal("someone@example.com", model.FreedbSubmitEmail);
            Assert.True(new SettingsViewModel(model, store).TrySave());
            Assert.Equal("someone@example.com", store.Load().FreedbSubmitEmail);
        }
        finally { folder.Delete(true); }
    }

    private static HttpResponseMessage Text(string text) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(text)) };

    private sealed record Recorded(HttpMethod Method, Uri Uri, Dictionary<string, string> Headers, string? Body);

    private sealed class RecordingHttp(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<Recorded> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var headers = request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
                .ToDictionary(pair => pair.Key, pair => string.Join(", ", pair.Value), StringComparer.OrdinalIgnoreCase);
            if (request.Content?.Headers.ContentType is { } type) headers["Content-Type"] = type.ToString();
            var body = request.Content is null ? null : Encoding.UTF8.GetString(await request.Content.ReadAsByteArrayAsync(token));
            Requests.Add(new(request.Method, request.RequestUri!, headers, body));
            return reply(request);
        }
    }
}
