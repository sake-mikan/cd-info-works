using System.Net;
using System.Text;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Metadata;

namespace CDInfoWorks.Tests;

public sealed class FreedbJapaneseTests
{
    private static MetadataQuery Query() => new(MusicBrainzFixtures.Toc(), null, null, null);

    [Theory]
    [InlineData(200, 1, false)]
    [InlineData(210, 2, true)]
    [InlineData(211, 2, false)]
    public async Task QueriesThenReadsJapaneseCandidates(int status, int count, bool legacyEncoding)
    {
        var encoding = legacyEncoding ? CodePagesEncodingProvider.Instance.GetEncoding(932)! : Encoding.UTF8;
        using var handler = new StubHttp(request =>
        {
            var query = request.RequestUri!.Query;
            Assert.Equal("freedbtest.dyndns.org", request.RequestUri.Host);
            string body;
            if (query.Contains("cmd=cddb+query", StringComparison.Ordinal))
            {
                Assert.Contains("+2302d903+3+150+16435+37417+731&", query);
                Assert.Contains("&proto=6", query);
                body = status == 200 ? "200 rock 2302d903 田村ゆかり / 秘密の扉から会いにきて\r\n" :
                    $"{status} matches follow\r\nrock 2302d903 田村ゆかり\r\nmisc 2302d904 別候補\r\n.\r\n";
            }
            else
            {
                var second = query.Contains("+misc+", StringComparison.Ordinal);
                Assert.StartsWith("?cmd=cddb+read+", query);
                var record = second ? "misc 2302d904" : "rock 2302d903";
                body = $"210 {record} CD database entry follows\nDTITLE=田村ゆかり / 秘密の扉\nDTITLE=から会いにきて\nDYEAR=2014\nTTITLE0=曲名\nTTITLE2=三曲目\n.\n";
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(encoding.GetBytes(body)) };
        });
        using var http = new HttpClient(handler);
        var results = await new FreedbJapaneseProvider(http).SearchAsync(Query(), default);
        Assert.Equal(count, results.Count);
        Assert.Equal(count + 1, handler.Calls);
        Assert.Equal(count, results.Select(r => r.Source.RecordId).Distinct().Count());
        var first = results[0];
        Assert.Equal(MetadataProviderIds.FreedbJapanese, first.Source.ProviderId);
        Assert.Equal("rock/2302d903", first.Source.RecordId);
        Assert.Equal(status == 211 ? MetadataMatchKind.FuzzyToc : MetadataMatchKind.ExactDiscId, first.MatchKind);
        Assert.Equal("秘密の扉から会いにきて", first.Release!.Title);
        Assert.Equal("田村ゆかり", Assert.Single(first.Release.Artists).Name);
        Assert.Equal(new[] { 1, 3 }, first.Release.Tracks.Select(t => t.Position));
        Assert.Equal("曲名", first.Fields[new(MetadataField.TrackTitle, 1)]);
    }

    [Fact]
    public async Task NoMatchIsNormalAndDoesNotReadAnEntry()
    {
        using var handler = new StubHttp(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("202 No match\n") });
        using var client = new HttpClient(handler);
        Assert.Empty(await new FreedbJapaneseProvider(client).SearchAsync(Query(), default));
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("210 match list\nrock 2302d903 unfinished")]
    [InlineData("200 ../rock 2302d903 invalid category")]
    [InlineData("<html>not a CDDB response</html>")]
    public async Task InvalidResponseDoesNotTriggerRead(string response)
    {
        using var handler = new StubHttp(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response) });
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<MetadataProviderException>(() => new FreedbJapaneseProvider(client).SearchAsync(Query(), default));
        Assert.Equal(MetadataProviderError.InvalidResponse, error.Error);
        Assert.Equal(1, handler.Calls);
    }
}
