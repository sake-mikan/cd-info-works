using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Metadata.CdInfoMaster;

namespace CDInfoWorks.Tests;

public sealed class CdInfoMasterSubmissionTests
{
    private static readonly DiscToc Toc = new([new(1, 0, TrackKind.Audio, false), new(2, 7500, TrackKind.Audio, false)], 16500);
    private const string Ticket = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQ";

    private static SubmissionRequest Request(Dictionary<FieldKey, string>? values = null, string? comment = null) => new(Toc,
        values ?? new Dictionary<FieldKey, string>
        {
            [new(MetadataField.AlbumTitle)] = "アルバム",
            [new(MetadataField.AlbumArtist)] = "歌手",
            [new(MetadataField.Barcode)] = "4988001234562",
            [new(MetadataField.CatalogNumber)] = "ABCD-1234",
            [new(MetadataField.ReleaseDate)] = "2024/5/1",
            [new(MetadataField.DiscNumber)] = "1/2",
            [new(MetadataField.TrackTitle, 1)] = "一曲目",
            [new(MetadataField.Isrc, 1)] = "jp-abc-24-00001",
            [new(MetadataField.TrackTitle, 2)] = "二曲目"
        }, SubmissionKind.Correction, "album_01", new("match", 12), comment);

    [Fact]
    public void PayloadHasExactlyTheAgreedShape()
    {
        var payload = CdInfoMasterSubmission.BuildPayload(Request(comment: "出典：ブックレット"), "1.2.0");
        Assert.Empty(payload.Problems);
        Assert.True(payload.CanSend);
        using var json = JsonDocument.Parse(payload.Json);
        var root = json.RootElement;
        Assert.Equal(["schema", "terms_version", "client", "kind", "target_public_id", "toc", "disc_ids", "identifiers", "album", "tracks",
            "evidence", "comment"], root.EnumerateObject().Select(p => p.Name));
        Assert.Equal(1, root.GetProperty("schema").GetInt32());
        Assert.Equal(CdInfoMasterSubmission.TermsVersion, root.GetProperty("terms_version").GetString());
        Assert.Equal("correction", root.GetProperty("kind").GetString());
        Assert.Equal("album_01", root.GetProperty("target_public_id").GetString());
        var toc = root.GetProperty("toc");
        Assert.Equal([150, 7650], toc.GetProperty("track_offsets").EnumerateArray().Select(e => e.GetInt32()));
        Assert.Equal(16650, toc.GetProperty("leadout_offset").GetInt32());
        Assert.Equal(2, toc.GetProperty("last_track").GetInt32());
        Assert.Equal(DiscIdentifiers.MusicBrainz(Toc), root.GetProperty("disc_ids").GetProperty("musicbrainz").GetString());
        Assert.Equal(DiscIdentifiers.Freedb(Toc), root.GetProperty("disc_ids").GetProperty("freedb").GetString());
        Assert.Equal("4988001234562", root.GetProperty("identifiers").GetProperty("jan").GetString());
        var album = root.GetProperty("album");
        Assert.Equal("2024-05-01", album.GetProperty("release_date").GetString());
        Assert.Equal(1, album.GetProperty("disc_number").GetInt32());
        Assert.Equal(2, album.GetProperty("disc_count").GetInt32());
        var tracks = root.GetProperty("tracks").EnumerateArray().ToArray();
        Assert.Equal(2, tracks.Length);
        Assert.Equal("JPABC2400001", tracks[0].GetProperty("isrc").GetString());
        Assert.Equal(JsonValueKind.Null, tracks[1].GetProperty("isrc").ValueKind);
        Assert.Equal(["number", "title", "artist", "isrc", "composer", "lyricist", "arranger"], tracks[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal("match", root.GetProperty("evidence").GetProperty("accuraterip").GetString());
        Assert.Equal(12, root.GetProperty("evidence").GetProperty("accuraterip_confidence").GetInt32());
        Assert.Equal("出典：ブックレット", root.GetProperty("comment").GetString());
    }

    [Fact]
    public void InvalidOptionalValuesAreLeftOutAndLongValuesAreReported()
    {
        var values = new Dictionary<FieldKey, string>
        {
            [new(MetadataField.Barcode)] = "4988001234568", // wrong check digit
            [new(MetadataField.ReleaseDate)] = "May 2024",
            [new(MetadataField.Genre)] = new string('x', 101),
            [new(MetadataField.TrackTitle, 2)] = new string('曲', 501)
        };
        var payload = CdInfoMasterSubmission.BuildPayload(Request(values), "1.2.0");
        Assert.Equal(["album.genre", "tracks[1].title"], payload.Problems);
        Assert.Equal(["album.title", "tracks[0].title"], payload.Missing);
        Assert.False(payload.CanSend);
        using var json = JsonDocument.Parse(payload.Json);
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("identifiers").GetProperty("jan").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("album").GetProperty("release_date").ValueKind);
        Assert.Throws<ArgumentException>(() => CdInfoMasterSubmission.BuildPayload(Request(), "1.2.0 beta"));
    }

    [Theory]
    [InlineData("4901234567894", true)]
    [InlineData("49123456", true)]
    [InlineData("4901234567890", false)]
    [InlineData("490123456789", false)]
    public void ChecksJanCheckDigit(string value, bool valid) => Assert.Equal(valid, CdInfoMasterSubmission.ValidJan(value));

    [Fact]
    public void VerifyUriCarriesOnlyTheAgreedParameters()
    {
        var uri = CdInfoMasterSubmission.VerifyUri(new("http://127.0.0.1:8930"), "nonce_nonce_nonce_1",
            Toc, new string('長', 50), 50123);
        Assert.Equal("/submit/verify", uri.AbsolutePath);
        var query = uri.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        Assert.Equal(["nonce", "disc_id", "tracks", "title", "port"], query.Keys);
        Assert.Equal(40, query["title"].Length);
        Assert.Equal("2", query["tracks"]);
        Assert.Throws<ArgumentException>(() => CdInfoMasterSubmission.VerifyUri(new("https://cdinfo-master.com"), "short", Toc, null, null));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CdInfoMasterSubmission.VerifyUri(new("https://cdinfo-master.com"), "nonce_nonce_nonce_1", Toc, null, 80));
    }

    [Fact]
    public async Task SubmitSendsTicketKeyAndBodyAndReadsTheReceipt()
    {
        HttpRequestMessage? sent = null;
        string? body = null;
        using var http = new HttpClient(new Handler(async request =>
        {
            sent = request;
            body = await request.Content!.ReadAsStringAsync();
            return Json(HttpStatusCode.Accepted, """{"submission_id":"sub_0123456789abcdef01234567","status":"queued"}""");
        }));
        var key = Guid.NewGuid();
        var result = await CdInfoMasterSubmission.SubmitAsync(http, new("https://cdinfo-master.com"), Ticket, key, "{}", "1.2.0", default);
        Assert.Equal(SubmissionOutcome.Accepted, result.Outcome);
        Assert.Equal("sub_0123456789abcdef01234567", result.SubmissionId);
        Assert.Equal("https://cdinfo-master.com/api/v1/submissions", sent!.RequestUri!.AbsoluteUri);
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal("Bearer " + Ticket, sent.Headers.Authorization!.ToString());
        Assert.Equal(key.ToString("D"), sent.Headers.GetValues("Idempotency-Key").Single());
        Assert.Equal("application/json", sent.Content!.Headers.ContentType!.MediaType);
        Assert.Equal("{}", body);
    }

    [Theory]
    [InlineData(400, """{"error":"invalid","fields":["toc.track_offsets"]}""", SubmissionOutcome.Invalid)]
    [InlineData(400, """{"error":"terms_outdated","terms_version":"2027-06-01"}""", SubmissionOutcome.TermsOutdated)]
    [InlineData(401, """{"error":"ticket_disc_mismatch"}""", SubmissionOutcome.TicketRejected)]
    [InlineData(409, """{"error":"idempotency_conflict"}""", SubmissionOutcome.Conflict)]
    [InlineData(429, """{"error":"disc_pending_limit"}""", SubmissionOutcome.RateLimited)]
    [InlineData(503, """{"error":"reception_stopped"}""", SubmissionOutcome.Unavailable)]
    [InlineData(202, """{"submission_id":"not-an-id"}""", SubmissionOutcome.Failed)]
    [InlineData(404, "", SubmissionOutcome.Failed)]
    public async Task InterpretsServerAnswers(int status, string json, SubmissionOutcome expected)
    {
        using var http = new HttpClient(new Handler(_ =>
        {
            var response = Json((HttpStatusCode)status, json);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(90));
            return Task.FromResult(response);
        }));
        var result = await CdInfoMasterSubmission.SubmitAsync(http, new("https://cdinfo-master.com"), Ticket, Guid.NewGuid(), "{}", "1.2.0", default);
        Assert.Equal(expected, result.Outcome);
        Assert.Equal(expected is SubmissionOutcome.RateLimited or SubmissionOutcome.Unavailable or SubmissionOutcome.Failed, result.KeepForRetry);
        if (expected == SubmissionOutcome.RateLimited) Assert.Equal(TimeSpan.FromSeconds(90), result.RetryAfter);
        if (expected == SubmissionOutcome.Invalid && status == 400) Assert.Equal(["toc.track_offsets"], result.Fields!);
        if (expected == SubmissionOutcome.TermsOutdated) Assert.Equal("2027-06-01", result.TermsVersion);
    }

    [Fact]
    public async Task NetworkFailureIsKeptForRetryAndNonHttpsSitesAreRefused()
    {
        using var http = new HttpClient(new Handler(_ => throw new HttpRequestException("down")));
        var result = await CdInfoMasterSubmission.SubmitAsync(http, new("https://cdinfo-master.com"), Ticket, Guid.NewGuid(), "{}", "1.2.0", default);
        Assert.Equal(SubmissionOutcome.Failed, result.Outcome);
        Assert.True(result.KeepForRetry);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            CdInfoMasterSubmission.SubmitAsync(http, new("http://example.com"), Ticket, Guid.NewGuid(), "{}", "1.2.0", default));
    }

    [Fact]
    public async Task LoopbackReceiverAcceptsOnlyTheMatchingNonce()
    {
        const string nonce = "nonce_nonce_nonce_1";
        using var receiver = new LoopbackTicketReceiver(nonce, "<p>ok</p>");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var waiting = receiver.WaitAsync(timeout.Token);

        Assert.StartsWith("HTTP/1.1 400", await GetAsync(receiver.Port, $"/callback?ticket={Ticket}&nonce=other_nonce_value"));
        Assert.StartsWith("HTTP/1.1 400", await GetAsync(receiver.Port, $"/callback?ticket=short&nonce={nonce}"));
        Assert.StartsWith("HTTP/1.1 400", await GetAsync(receiver.Port, $"/elsewhere?ticket={Ticket}&nonce={nonce}"));
        Assert.False(waiting.IsCompleted);
        var answer = await GetAsync(receiver.Port, $"/callback?ticket={Ticket}&nonce={nonce}");
        Assert.StartsWith("HTTP/1.1 200", answer);
        Assert.Equal(Ticket, await waiting);
    }

    [Fact]
    public async Task ConnectionDroppedWhileReadingTheAnswerIsKeptForRetry()
    {
        using var http = new HttpClient(new Handler(_ => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.Accepted) { Content = new StreamContent(new BrokenStream()) })));
        var result = await CdInfoMasterSubmission.SubmitAsync(http, new("https://cdinfo-master.com"), Ticket, Guid.NewGuid(), "{}", "1.2.0", default);
        Assert.Equal(SubmissionOutcome.Failed, result.Outcome);
        Assert.Equal("network", result.Error);
        Assert.True(result.KeepForRetry);
    }

    [Fact]
    public async Task IdleConnectionDoesNotHoldUpTheCallback()
    {
        const string nonce = "nonce_nonce_nonce_1";
        using var receiver = new LoopbackTicketReceiver(nonce, "<p>ok</p>");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var waiting = receiver.WaitAsync(timeout.Token);
        using var idle = new TcpClient();
        await idle.ConnectAsync(IPAddress.Loopback, receiver.Port); // Sends nothing, like a browser preconnect.
        // The idle connection stays open for the receiver's whole 5-second read timeout, so the callback must not wait behind it.
        var callback = GetAsync(receiver.Port, $"/callback?ticket={Ticket}&nonce={nonce}");
        Assert.Equal(Ticket, await waiting.WaitAsync(TimeSpan.FromSeconds(4)));
        Assert.StartsWith("HTTP/1.1 200", await callback);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("2027-01-01", false)]
    [InlineData("2026-06-01", false)]
    [InlineData("2027-06-01", true)]
    [InlineData("garbage", false)]
    public void RecognisesNewerTerms(string? required, bool newer) => Assert.Equal(newer, CdInfoMasterSubmission.IsNewerTerms(required));

    [Fact]
    public async Task LoopbackReceiverStopsWhenCancelled()
    {
        using var receiver = new LoopbackTicketReceiver("nonce_nonce_nonce_1", "");
        using var cancel = new CancellationTokenSource();
        var waiting = receiver.WaitAsync(cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    private static async Task<string> GetAsync(int port, string target)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET {target} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"));
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class BrokenStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("connection reset");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("connection reset"));
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }
}

public sealed class CdInfoMasterSubmitWindowTests
{
    [Theory]
    [InlineData(new[] { 1 }, "1")]
    [InlineData(new[] { 1, 2, 3, 4, 5, 6, 7, 8 }, "1–8")]
    [InlineData(new[] { 1, 2, 3, 5, 7, 8 }, "1–3, 5, 7–8")]
    public void TrackRangesCollapsesRuns(int[] numbers, string expected) =>
        Assert.Equal(expected, CDInfoWorks.Desktop.Views.CdInfoMasterSubmitWindow.TrackRanges(numbers));
}
