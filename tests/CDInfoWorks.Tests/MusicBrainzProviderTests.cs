using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Metadata.MusicBrainz;

namespace CDInfoWorks.Tests;

public sealed class MusicBrainzProviderTests
{
    private sealed class Clock : IMusicBrainzClock
    {
        public DateTimeOffset UtcNow { get; private set; } = new(2026, 11, 17, 0, 0, 0, TimeSpan.Zero);
        public List<TimeSpan> Delays { get; } = [];
        public Task DelayAsync(TimeSpan delay, CancellationToken token)
        { token.ThrowIfCancellationRequested(); Delays.Add(delay); UtcNow += delay; return Task.CompletedTask; }
    }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public List<Uri> Uris { get; } = [];
        public List<string> UserAgents { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Uris.Add(request.RequestUri!); UserAgents.Add(request.Headers.UserAgent.ToString());
            return send(request, token);
        }
    }
    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    private static MusicBrainzOptions Options => new("https://example.invalid/test-contact");
    private static Task<IReadOnlyList<MetadataCandidate>> Search(MusicBrainzProvider provider, CancellationToken token = default) =>
        provider.SearchAsync(new(MusicBrainzFixtures.Toc(), null, null, null), token);
    private static MusicBrainzProvider Provider(HttpClient http, Clock? clock = null, MusicBrainzOptions? options = null) =>
        new(http, options ?? Options, new(clock ?? new()));

    [Fact]
    public void UserVerifiedCdFixtureReproducesBothIds()
    {
        Assert.Equal(MusicBrainzFixtures.DiscId, DiscIdentifiers.MusicBrainz(MusicBrainzFixtures.Toc()));
        Assert.Equal("2302d903", DiscIdentifiers.Freedb(MusicBrainzFixtures.Toc()));
    }

    [Fact]
    public void ExactUriNeverEnablesFuzzyLookupOrStubs()
    {
        var uri = MusicBrainzProvider.DiscUri(MusicBrainzFixtures.DiscId);
        Assert.Equal("https://musicbrainz.org/ws/2/discid/Wdyvyo6KE2NC65LU5dwmOJfR15Q-?fmt=json&cdstubs=no", uri.OriginalString);
        Assert.DoesNotContain("toc=", uri.Query);
        Assert.Contains("work-level-rels", MusicBrainzProvider.ReleaseUri(MusicBrainzFixtures.Release1).Query);
    }

    [Theory]
    [InlineData("../release/x")]
    [InlineData("Wdyvyo6KE2NC65LU5dwmOJfR15Q-?toc=1")]
    [InlineData("")]
    public void InvalidDiscIdsNeverProduceUris(string id) => Assert.Throws<ArgumentException>(() => MusicBrainzProvider.DiscUri(id));

    [Fact]
    public async Task CoverSearchUsesAlbumAndArtistAndKeepsEditionsSeparate()
    {
        const string album = "アルバム \"特別版\"";
        using var handler = new Handler((_, _) => Task.FromResult(Json($$"""
            {"releases":[
              {"id":"{{MusicBrainzFixtures.Release1}}","title":"アルバム","country":"JP","barcode":"123",
               "artist-credit":[{"name":"アーティスト"}]},
              {"id":"{{MusicBrainzFixtures.Release2}}","title":"アルバム","country":"US"},
              {"id":"different","title":"Broken"}]}
            """)));
        using var http = new HttpClient(handler);
        var releases = await Provider(http).SearchCoverReleasesAsync(album, "アーティスト", default);
        var uri = Assert.Single(handler.Uris);
        Assert.Equal("/ws/2/release/", uri.AbsolutePath);
        Assert.Contains("release:\"アルバム \\\"特別版\\\"\" AND artist:\"アーティスト\"", Uri.UnescapeDataString(uri.Query));
        Assert.Equal(2, releases.Count);
        Assert.Equal("アーティスト", releases[0].Artist);
        Assert.Equal("JP · 123", releases[0].Edition);
        Assert.Equal("US", releases[1].Edition);
    }

    [Theory]
    [InlineData("instrument arranger")]
    [InlineData("vocal arranger")]
    [InlineData("orchestrator")]
    public async Task ArrangerSubtypesAppearInTrackFieldsWhileKeepingTheirOriginalRole(string role)
    {
        using var handler = new Handler((request, _) => Task.FromResult(Json(request.RequestUri!.AbsolutePath.Contains("discid")
            ? MusicBrainzFixtures.Lookup(MusicBrainzFixtures.Release1)
            : MusicBrainzFixtures.Release().Replace("\"type\":\"arranger\"", $"\"type\":\"{role}\"", StringComparison.Ordinal))));
        using var http = new HttpClient(handler);
        var candidate = Assert.Single(await Search(Provider(http)));
        var credit = Assert.Single(candidate.Release!.Tracks[0].Credits, credit => credit.Role == role);
        var comparable = MetadataComparison.WithComparableFields(candidate);
        Assert.Equal(credit.Name, comparable.Fields[new(MetadataField.Arranger, 1)]);
        Assert.False(comparable.Fields.ContainsKey(new(MetadataField.Arranger, 2)));
    }

    [Fact]
    public async Task KeepsReleasesProvenanceJapaneseAndActualCredits()
    {
        var clock = new Clock();
        using var handler = new Handler((req, _) => Task.FromResult(Json(req.RequestUri!.AbsolutePath.Contains("discid")
            ? MusicBrainzFixtures.Lookup(MusicBrainzFixtures.Release1, MusicBrainzFixtures.Release2)
            : MusicBrainzFixtures.Release(req.RequestUri.Segments[^1]))));
        using var http = new HttpClient(handler);
        var result = await Search(Provider(http, clock));
        Assert.Equal(2, result.Count);
        Assert.NotEqual(result[0].Id, result[1].Id);
        Assert.Equal(MusicBrainzFixtures.Release2, result[1].Source.RecordId);
        var candidate = result[0];
        Assert.Equal(MetadataMatchKind.ExactDiscId, candidate.MatchKind);
        Assert.Equal("musicbrainz", candidate.Source.ProviderId);
        Assert.Equal(new Uri("https://musicbrainz.org/release/" + MusicBrainzFixtures.Release1), candidate.Source.SourceUri);
        Assert.Equal(new DateTimeOffset(2026, 11, 17, 0, 0, 1, TimeSpan.Zero), candidate.Source.RetrievedAt);
        var r = candidate.Release!;
        Assert.Equal("秘密の扉から会いにきて", r.Title);
        Assert.Equal("田村ゆかり", r.Artists[0].Name);
        Assert.Equal("Tamura, Yukari", r.Artists[0].SortName);
        Assert.Equal(new[] { 1, 2, 3 }, r.Tracks.Select(t => t.Position));
        Assert.Equal("01", r.Tracks[0].Number);
        Assert.Equal("TEST-001", r.Labels[0].CatalogNumber);
        Assert.Equal(new[] { "arranger", "composer", "lyricist" }, r.Tracks[0].Credits.Select(c => c.Role));
        Assert.NotNull(r.Tracks[0].Credits[1].WorkId);
        Assert.Empty(r.Tracks[1].Credits);
        Assert.Empty(r.Tracks[1].Artists); // No album-artist guess.
        Assert.All(handler.UserAgents, ua => Assert.Contains("CDInfoWorks/0.1.0", ua));
        Assert.Equal(3, handler.Uris.Count);
        Assert.All(clock.Delays, delay => Assert.True(delay >= TimeSpan.FromSeconds(1)));
    }

    [Theory]
    [InlineData(404)]
    [InlineData(200)]
    public async Task NoMatchesIsNormal(int status)
    {
        using var handler = new Handler((_, _) => Task.FromResult(Json(MusicBrainzFixtures.Lookup(), (HttpStatusCode)status)));
        using var http = new HttpClient(handler);
        Assert.Empty(await Search(Provider(http)));
        Assert.Single(handler.Uris);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"id\":42,\"releases\":[]}")]
    public async Task InvalidJsonOrShapeIsControlledError(string json)
    {
        using var handler = new Handler((_, _) => Task.FromResult(Json(json)));
        using var http = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<MetadataProviderException>(() => Search(Provider(http)));
        Assert.Equal(MetadataProviderError.InvalidResponse, error.Error);
        Assert.DoesNotContain(json, error.Message);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(503)]
    public async Task RetryAfterIsRespectedAcrossRetries(int status)
    {
        var clock = new Clock(); var calls = 0;
        using var handler = new Handler((_, _) =>
        {
            var response = Json(MusicBrainzFixtures.Lookup(), calls++ == 0 ? (HttpStatusCode)status : HttpStatusCode.OK);
            if (calls == 1) response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return Task.FromResult(response);
        });
        using var http = new HttpClient(handler);
        Assert.Empty(await Search(Provider(http, clock)));
        Assert.Equal(2, calls);
        Assert.Equal(TimeSpan.FromSeconds(7), Assert.Single(clock.Delays));
    }

    [Fact]
    public async Task RetryBudgetAndHttpDatePersistForNextSearch()
    {
        var clock = new Clock();
        using var handler = new Handler((_, _) =>
        {
            var response = Json("private response", HttpStatusCode.ServiceUnavailable);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(clock.UtcNow.AddSeconds(9));
            return Task.FromResult(response);
        });
        using var http = new HttpClient(handler);
        var provider = Provider(http, clock, Options with { MaxRetries = 1 });
        var error = await Assert.ThrowsAsync<MetadataProviderException>(() => Search(provider));
        Assert.Equal(MetadataProviderError.RateLimited, error.Error);
        Assert.Equal(2, handler.Uris.Count);
        await Assert.ThrowsAsync<MetadataProviderException>(() => Search(provider));
        Assert.Equal(4, handler.Uris.Count);
        Assert.Equal(3, clock.Delays.Count);
        Assert.All(clock.Delays, d => Assert.Equal(TimeSpan.FromSeconds(9), d));
        Assert.DoesNotContain("private", error.Message);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(500)]
    public async Task OtherHttpErrorsAreNotRetried(int status)
    {
        using var handler = new Handler((_, _) => Task.FromResult(Json("secret", (HttpStatusCode)status)));
        using var http = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<MetadataProviderException>(() => Search(Provider(http)));
        Assert.Equal(MetadataProviderError.Http, error.Error);
        Assert.Equal(status, error.StatusCode);
        Assert.Single(handler.Uris);
    }

    [Fact]
    public async Task DnsFailureDoesNotExposeExceptionData()
    {
        using var handler = new Handler((_, _) => throw new HttpRequestException("private DNS details"));
        using var http = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<MetadataProviderException>(() => Search(Provider(http)));
        Assert.Equal(MetadataProviderError.Network, error.Error);
        Assert.DoesNotContain("private", error.ToString());
    }

    [Fact]
    public async Task TimeoutIsDistinctFromUserCancellation()
    {
        using var handler = new Handler(async (_, token) => { await Task.Delay(Timeout.Infinite, token); return Json("{}"); });
        using var http = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<MetadataProviderException>(() => Search(Provider(http, options: Options with { RequestTimeout = TimeSpan.FromMilliseconds(30) })));
        Assert.Equal(MetadataProviderError.Timeout, error.Error);
        using var cts = new CancellationTokenSource();
        var task = Search(Provider(http), cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task PreCancellationDoesNotSend()
    {
        using var handler = new Handler((_, _) => Task.FromResult(Json("{}")));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Search(Provider(http), new CancellationToken(true)));
        Assert.Empty(handler.Uris);
    }

    [Theory]
    [InlineData("  maintainer+disc@example.invalid  ", "maintainer+disc@example.invalid")]
    [InlineData("https://example.invalid/test-contact", "https://example.invalid/test-contact")]
    public async Task SendsLookupWithConfiguredContact(string input, string expectedContact)
    {
        using var handler = new Handler((_, _) => Task.FromResult(Json(MusicBrainzFixtures.Lookup())));
        using var http = new HttpClient(handler);
        Assert.Empty(await Search(Provider(http, options: new MusicBrainzOptions(input))));
        Assert.Equal(MusicBrainzProvider.DiscUri(MusicBrainzFixtures.DiscId), Assert.Single(handler.Uris));
        Assert.Equal($"CDInfoWorks/0.1.0 ({expectedContact})", Assert.Single(handler.UserAgents));
    }

    [Fact]
    public async Task DesktopLookupSendsTheProjectContact()
    {
        using var handler = new Handler((_, _) => Task.FromResult(Json(MusicBrainzFixtures.Lookup())));
        using var http = new HttpClient(handler);
        var provider = CDInfoWorks.Desktop.App.CreateMusicBrainzProvider(http, "1.2.3");

        Assert.Empty(await Search(provider));
        Assert.Equal("CDInfoWorks/1.2.3 (https://cdinfo-master.com/contact/)", Assert.Single(handler.UserAgents));
    }

    [Theory]
    [InlineData("")]
    [InlineData("mailto:invented@example.invalid")]
    [InlineData("Maintainer <maintainer@example.invalid>")]
    [InlineData("maintainer@example.invalid,other@example.invalid")]
    [InlineData("maintainer@example.invalid\r\nHeader: value")]
    [InlineData("https://user:password@example.invalid")]
    [InlineData("https://example.invalid/\r\nHeader: value")]
    public void InvalidContactIsRejected(string contact)
    {
        var error = Assert.Throws<MetadataProviderException>(() => new MusicBrainzOptions(contact).UserAgent());
        Assert.Equal(MetadataProviderError.Configuration, error.Error);
    }

    [Fact]
    public void MissingOptionalDataStaysAbsent()
    {
        using var json = JsonDocument.Parse($$"""{"id":"{{MusicBrainzFixtures.Release1}}","title":"日本語","media":[{"position":1}]}""");
        var candidate = Assert.Single(MusicBrainzMapper.MapRelease(json.RootElement, MusicBrainzFixtures.Release1, MusicBrainzFixtures.DiscId, [1], DateTimeOffset.UtcNow));
        Assert.Null(candidate.Release!.Barcode);
        Assert.Null(candidate.Release.Date);
        Assert.Empty(candidate.Release.Tracks);
        Assert.Single(candidate.Fields);
    }

    [Theory]
    [InlineData("wrong-id")]
    [InlineData("wrong-type")]
    [InlineData("wrong-disc")]
    [InlineData("duplicate-track")]
    [InlineData("wrong-count")]
    public void InconsistentDetailIsRejected(string mutation)
    {
        var node = JsonNode.Parse(MusicBrainzFixtures.Release())!;
        var medium = node["media"]![0]!;
        switch (mutation)
        {
            case "wrong-id": node["id"] = MusicBrainzFixtures.Release2; break;
            case "wrong-type": node["title"] = 123; break;
            case "wrong-disc": medium["discs"]![0]!["id"] = "different"; break;
            case "duplicate-track": medium["tracks"]![0]!["position"] = 1; break;
            case "wrong-count": medium["track-count"] = 4; break;
        }
        using var json = JsonDocument.Parse(node.ToJsonString());
        Assert.Throws<MetadataProviderException>(() => MusicBrainzMapper.MapRelease(json.RootElement,
            MusicBrainzFixtures.Release1, MusicBrainzFixtures.DiscId, [1], DateTimeOffset.UtcNow));
    }

    [Fact]
    public void SameReleaseWithTwoMatchingMediaRemainsTwoCandidates()
    {
        var node = JsonNode.Parse(MusicBrainzFixtures.Release())!;
        var second = node["media"]![0]!.DeepClone(); second["position"] = 2;
        node["media"]!.AsArray().Add(second);
        using var json = JsonDocument.Parse(node.ToJsonString());
        var result = MusicBrainzMapper.MapRelease(json.RootElement, MusicBrainzFixtures.Release1, MusicBrainzFixtures.DiscId, [1, 2], DateTimeOffset.UtcNow);
        Assert.Equal(new[] { 1, 2 }, result.Select(c => c.Release!.MediumPosition));
    }
}
