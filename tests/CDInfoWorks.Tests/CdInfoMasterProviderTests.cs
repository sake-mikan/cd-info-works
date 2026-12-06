using System.Net;
using System.Text;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Exporting;
using CDInfoWorks.Infrastructure.Metadata;

namespace CDInfoWorks.Tests;

public sealed class CdInfoMasterProviderTests
{
    [Fact]
    public async Task ExactLookupKeepsReleaseIdentityAndNativeCredits()
    {
        var toc = MusicBrainzFixtures.Toc();
        var discId = DiscIdentifiers.MusicBrainz(toc);
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.StartsWith("/api/v1/disc-lookup?musicbrainz_disc_id=" + discId + "&jan=1111111111111&track_lengths_ms=", request.RequestUri!.PathAndQuery);
            return Json(Payload("disc_id", discId));
        }));
        var provider = new CdInfoMasterProvider(http, new("https://example.test"));
        var row = Assert.Single(await provider.SearchAsync(new(toc, "1111111111111", null, null), default));
        Assert.Equal(MetadataMatchKind.ExactDiscId, row.MatchKind);
        Assert.Equal(MetadataProviderIds.CdInfoMaster, row.Source.ProviderId);
        Assert.Equal("/albums/12345678901230/", row.Source.SourceUri!.AbsolutePath);
        Assert.Equal("編曲者", row.Fields[new(MetadataField.Arranger, 1)]);
        Assert.Equal("アルバム", row.Fields[new(MetadataField.AlbumTitle)]);
        Assert.Equal("ヨミ", row.Release!.Artists[0].SortName);
        var selections = row.Fields.ToDictionary(pair => pair.Key,
            pair => new FieldSelection(pair.Value, ValueOrigin.Provider, row.Id));
        var tags = FfmpegAlbumExporter.BuildTags(selections, [row], 1, 1);
        Assert.Equal("アルバムノヨミ", tags["albumsort"]);
        Assert.Equal("ヨミ", tags["albumartistsort"]);
        Assert.Equal("キョクノヨミ", tags["titlesort"]);
        Assert.Equal("ウタイテノヨミ", tags["artistsort"]);
        Assert.Equal("サッキョクシャノヨミ", tags["composersort"]);
        selections[new(MetadataField.TrackArtist, 1)] = new("別の歌手", ValueOrigin.User, null);
        Assert.DoesNotContain("artistsort", FfmpegAlbumExporter.BuildTags(selections, [row], 1, 1).Keys);
    }

    [Fact]
    public async Task VerifiesFullOrderedLengthsForTimingCandidates()
    {
        var toc = new DiscToc([new(1, 0, TrackKind.Audio, false), new(2, 7500, TrackKind.Audio, false)], 16500);
        const string tracks = """[{"number":1,"title":"一","length_milliseconds":101500},{"number":2,"title":"二","length_milliseconds":120000}]""";
        string WithTracks(string text) => $$"""
            {"schema":1,"candidates":[{"id":"timed","title":"曲数・曲長","disc_number":1,"disc_count":1,"matched_by":"track_lengths","tracks":{{text}}}]}
            """;
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.EndsWith("&track_lengths_ms=100000,120000", request.RequestUri!.Query);
            return Json(WithTracks(tracks));
        }));
        var provider = new CdInfoMasterProvider(http, new("https://example.test"));
        Assert.Equal(MetadataMatchKind.FuzzyToc, Assert.Single(await provider.SearchAsync(new(toc, null, null, null), default)).MatchKind);
        using var incorrect = new HttpClient(new Handler(_ => Json(WithTracks(tracks.Replace("120000", "125000")))));
        var invalid = await Assert.ThrowsAsync<MetadataProviderException>(() =>
            new CdInfoMasterProvider(incorrect, new("https://example.test")).SearchAsync(new(toc, null, null, null), default));
        Assert.Equal(MetadataProviderError.InvalidResponse, invalid.Error);
    }

    [Fact]
    public async Task ProductSearchDoesNotClaimAnExactDiscMatch()
    {
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Equal("?jan=1234567890123&catalog_number=ALT123", request.RequestUri!.Query);
            return Json(Payload("identifiers", ""));
        }));
        var row = Assert.Single(await new CdInfoMasterProvider(http, new("https://example.test"))
            .SearchAsync(new(null, "１２３４５６７８９０１２３", "ALT123", null), default));
        Assert.Equal(MetadataMatchKind.ExactProductIdentifier, row.MatchKind);
        Assert.Equal("DS-123", row.Fields[new(MetadataField.CatalogNumber)]);
    }

    [Fact]
    public async Task AValidNoResultResponseIsDifferentFromAnUndeployedApi()
    {
        using var http = new HttpClient(new Handler(_ => Json("""{"schema":1,"candidates":[]}""")));
        using var missing = new HttpClient(new Handler(_ => new(HttpStatusCode.NotFound)));
        using var fallback = new HttpClient(new Handler(_ => new(HttpStatusCode.OK)
        { Content = new StringContent("<html>static site</html>", Encoding.UTF8, "text/html") }));
        var query = new MetadataQuery(null, null, "DS-123", null);
        var uri = new Uri("https://example.test");
        Assert.Empty(await new CdInfoMasterProvider(http, uri).SearchAsync(query, default));
        var notDeployed = await Assert.ThrowsAsync<MetadataProviderException>(() => new CdInfoMasterProvider(missing, uri).SearchAsync(query, default));
        var spa = await Assert.ThrowsAsync<MetadataProviderException>(() => new CdInfoMasterProvider(fallback, uri).SearchAsync(query, default));
        Assert.Equal(404, notDeployed.StatusCode);
        Assert.Equal(MetadataProviderError.InvalidResponse, spa.Error);
    }

    private static string Payload(string kind, string discId) => $$"""
      {"schema":1,"candidates":[{"id":"12345678901230","matched_by":"{{kind}}","musicbrainz_disc_id":"{{discId}}",
        "title":"アルバム","title_sort":"アルバムノヨミ","artist":"歌手","artist_sort":"ヨミ","jan":"1234567890123",
        "catalog_number":"DS-123","catalog_numbers":["ALT-123"],"disc_number":1,"disc_count":1,
        "tracks":[{"number":1,"title":"曲","title_sort":"キョクノヨミ","artist":"歌い手","artist_sort":"ウタイテノヨミ",
        "composer":"作曲者","composer_sort":"サッキョクシャノヨミ","arranger":"編曲者","length_milliseconds":129000}]}]}
      """;

    private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK)
    { Content = new StringContent(content, Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> get) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(get(request));
    }
}
