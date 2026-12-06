using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Infrastructure.Metadata.MusicBrainz;

public sealed class MusicBrainzProvider : IMetadataProvider
{
    private readonly HttpClient http;
    private readonly MusicBrainzOptions options;
    private readonly MusicBrainzRequestGate gate;
    private readonly string userAgent;
    private const int MaximumResponseBytes = 8 * 1024 * 1024;
    private const string ReleaseIncludes = "recordings+artist-credits+labels+release-groups+discids+recording-level-rels+work-rels+work-level-rels+artist-rels+genres+isrcs";

    public MusicBrainzProvider(HttpClient http, MusicBrainzOptions options, MusicBrainzRequestGate? gate = null)
    {
        this.http = http;
        this.options = options;
        this.gate = gate ?? MusicBrainzRequestGate.Shared;
        userAgent = options.UserAgent();
    }

    public ProviderDescriptor Descriptor { get; } = new(MetadataProviderIds.MusicBrainz, new(true, false, false, false));

    public static Uri DiscUri(string discId)
    {
        if (!Regex.IsMatch(discId, @"\A[A-Za-z0-9._]{27}-\z", RegexOptions.CultureInvariant))
            throw new ArgumentException("Invalid MusicBrainz Disc ID.", nameof(discId));
        // The discid endpoint includes media and disc IDs by default and rejects them as explicit includes.
        return new Uri($"https://musicbrainz.org/ws/2/discid/{discId}?fmt=json&cdstubs=no");
    }

    public static Uri ReleaseUri(string releaseId)
    {
        if (!Guid.TryParseExact(releaseId, "D", out _)) throw new ArgumentException("Invalid release MBID.", nameof(releaseId));
        return new Uri($"https://musicbrainz.org/ws/2/release/{releaseId}?fmt=json&inc={ReleaseIncludes}");
    }

    public Task<IReadOnlyList<MetadataCandidate>> SearchAsync(MetadataQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Toc is null) throw new ArgumentException("A TOC is required for exact lookup.", nameof(query));
        return SearchDiscAsync(DiscIdentifiers.MusicBrainz(query.Toc), cancellationToken);
    }

    public async Task<IReadOnlyList<MetadataCandidate>> SearchDiscAsync(string discId, CancellationToken cancellationToken)
    {
        using var lookup = await GetJsonAsync(DiscUri(discId), true, cancellationToken).ConfigureAwait(false);
        if (lookup is null) return [];
        var releases = MusicBrainzMapper.ReadLookup(lookup.RootElement, discId);
        var candidates = new List<MetadataCandidate>();
        foreach (var release in releases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var detail = await GetJsonAsync(ReleaseUri(release.Id), false, cancellationToken).ConfigureAwait(false);
            candidates.AddRange(MusicBrainzMapper.MapRelease(detail!.RootElement, release.Id, discId,
                release.MatchingMedia, gate.Clock.UtcNow));
        }
        return candidates;
    }

    public async Task<IReadOnlyList<CoverRelease>> SearchCoverReleasesAsync(string album, string artist, CancellationToken token)
    {
        static string Phrase(string value) => "\"" + value.Trim().Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        var query = $"release:{Phrase(album)}";
        if (!string.IsNullOrWhiteSpace(artist)) query += $" AND artist:{Phrase(artist)}";
        var uri = new Uri($"https://musicbrainz.org/ws/2/release/?fmt=json&limit=15&query={Uri.EscapeDataString(query)}");
        using var json = await GetJsonAsync(uri, false, token).ConfigureAwait(false);
        var root = json!.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw InvalidResponse();
        if (!root.TryGetProperty("releases", out var releases) && root.TryGetProperty("count", out var count) &&
            count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out var total) && total == 0) return [];
        if (releases.ValueKind != JsonValueKind.Array) throw InvalidResponse();
        static string? Read(JsonElement item, string key) => item.ValueKind == JsonValueKind.Object &&
            item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var results = new List<CoverRelease>();
        var ids = new HashSet<Guid>();
        foreach (var release in releases.EnumerateArray().Take(15))
        {
            if (!Guid.TryParseExact(Read(release, "id"), "D", out var id) || !ids.Add(id) ||
                Read(release, "title") is not { Length: > 0 } title) continue;
            var credits = release.TryGetProperty("artist-credit", out var credit) && credit.ValueKind == JsonValueKind.Array
                ? string.Concat(credit.EnumerateArray().Select(entry =>
                    (Read(entry, "name") ?? (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("artist", out var entity)
                        ? Read(entity, "name") : null) ?? "") + (Read(entry, "joinphrase") ?? ""))) : "";
            results.Add(new(id, title, credits, Read(release, "date"), Read(release, "country"), Read(release, "barcode")));
        }
        return results;
    }

    private async Task<JsonDocument?> GetJsonAsync(Uri uri, bool missingIsEmpty, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var lease = await gate.EnterAsync(cancellationToken).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(options.RequestTimeout);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.UserAgent.ParseAdd(userAgent);
                request.Headers.Accept.ParseAdd("application/json");
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                {
                    var retry = response.Headers.RetryAfter;
                    var until = retry?.Date ?? gate.Clock.UtcNow.Add(retry?.Delta ?? TimeSpan.FromSeconds(2 * (attempt + 1)));
                    gate.DeferUntil(until);
                    if (attempt < options.MaxRetries) continue;
                    throw new MetadataProviderException(MetadataProviderError.RateLimited, (int)response.StatusCode);
                }
                if (response.StatusCode == HttpStatusCode.NotFound && missingIsEmpty) return null;
                if (!response.IsSuccessStatusCode)
                    throw new MetadataProviderException(MetadataProviderError.Http, (int)response.StatusCode);
                if (response.Content.Headers.ContentLength > MaximumResponseBytes) throw InvalidResponse();
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                using var buffer = new MemoryStream();
                var chunk = new byte[16384];
                int read;
                while ((read = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) != 0)
                {
                    if (buffer.Length + read > MaximumResponseBytes) throw InvalidResponse();
                    buffer.Write(chunk, 0, read);
                }
                cancellationToken.ThrowIfCancellationRequested();
                return JsonDocument.Parse(buffer.ToArray(), new JsonDocumentOptions { MaxDepth = 64 });
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            { throw new MetadataProviderException(MetadataProviderError.Timeout); }
            catch (HttpRequestException) { throw new MetadataProviderException(MetadataProviderError.Network); }
            catch (IOException) { throw new MetadataProviderException(MetadataProviderError.Network); }
            catch (JsonException) { throw InvalidResponse(); }
        }
    }

    internal static MetadataProviderException InvalidResponse() => new(MetadataProviderError.InvalidResponse);
}

public sealed record CoverRelease(Guid Id, string Title, string Artist, string? Date, string? Country, string? Barcode)
{
    public string Edition => string.Join(" · ", new[] { Date, Country, Barcode }.Where(s => !string.IsNullOrWhiteSpace(s)));
}
