using System.Net;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Networking;

namespace CDInfoWorks.Infrastructure.Metadata;

public sealed record FrontCover(byte[] Bytes, string Extension)
{
    public const int MaximumBytes = 8 * 1024 * 1024;

    public static FrontCover FromBytes(byte[] bytes)
    {
        if (bytes.Length > MaximumBytes) throw new InvalidDataException("Cover image is too large.");
        if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xd8, 0xff })) return new(bytes, ".jpg");
        if (bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return new(bytes, ".png");
        throw new InvalidDataException("Expected a JPEG or PNG image.");
    }
}

public sealed class CoverArtArchive(HttpClient http)
{
    private readonly Dictionary<Guid, FrontCover> cache = [];

    public static Guid? ExactReleaseId(MetadataCandidate? candidate) =>
        candidate is { MatchKind: MetadataMatchKind.ExactDiscId, Source.ProviderId: MetadataProviderIds.MusicBrainz } &&
        Guid.TryParseExact(candidate.Source.RecordId, "D", out var id) ? id : null;

    public async Task<FrontCover?> GetFrontAsync(Guid releaseId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (cache) if (cache.TryGetValue(releaseId, out var previous)) return previous;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var release = new Uri($"https://coverartarchive.org/release/{releaseId:D}/");
        var cover = await FetchAsync(new(release, "front-500"), timeout.Token).ConfigureAwait(false) ??
            await FetchAsync(new(release, "front"), timeout.Token).ConfigureAwait(false);
        if (cover is not null)
        {
            lock (cache)
            {
                if (cache.Count >= 8) cache.Remove(cache.Keys.First());
                cache[releaseId] = cover;
            }
        }
        return cover;
    }

    private async Task<FrontCover?> FetchAsync(Uri uri, CancellationToken token)
    {
        for (var hop = 0; hop < 5; hop++)
        {
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                if (response.Headers.Location is not { } location) throw new InvalidDataException("Cover redirect has no destination.");
                uri = FollowRedirect(uri, location);
                continue;
            }
            response.EnsureSuccessStatusCode();
            var bytes = await BoundedResponse.ReadAsync(response.Content, FrontCover.MaximumBytes, token).ConfigureAwait(false);
            var cover = FrontCover.FromBytes(bytes);
            var type = response.Content.Headers.ContentType?.MediaType;
            if (type == "application/octet-stream" || (type, cover.Extension) is ("image/jpeg", ".jpg") or ("image/png", ".png"))
                return cover;
            throw new InvalidDataException("Unexpected cover image content type.");
        }
        throw new InvalidDataException("Too many cover redirects.");
    }

    private static Uri FollowRedirect(Uri source, Uri location)
    {
        var target = new Uri(source, location);
        if (target.Scheme is not ("http" or "https") || !target.IsDefaultPort || target.UserInfo.Length != 0 ||
            !(target.IdnHost is "coverartarchive.org" or "archive.org" || target.IdnHost.EndsWith(".archive.org", StringComparison.Ordinal)))
            throw new InvalidDataException("Cover redirect is outside the archive.");
        return new UriBuilder(target) { Scheme = "https", Port = -1 }.Uri;
    }
}
