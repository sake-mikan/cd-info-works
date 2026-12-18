using System.Globalization;
using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Networking;

namespace CDInfoWorks.Infrastructure.Metadata;

public sealed class CdInfoMasterProvider(HttpClient http, Uri baseUrl) : IMetadataProvider
{
    private const int MaximumResponseBytes = 2 * 1024 * 1024;
    private const int MaximumCandidates = 32;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public ProviderDescriptor Descriptor { get; } = new(MetadataProviderIds.CdInfoMaster, new(true, false, true, true));

    /// <summary>The site the provider talks to; submissions go to the same site.</summary>
    public Uri BaseUrl => baseUrl;

    public Task<CdInfoMaster.SubmissionResult> SubmitAsync(string ticket, Guid idempotencyKey, string payload, string clientVersion,
        CancellationToken cancellationToken) =>
        CdInfoMaster.CdInfoMasterSubmission.SubmitAsync(http, baseUrl, ticket, idempotencyKey, payload, clientVersion, cancellationToken);

    public async Task<IReadOnlyList<MetadataCandidate>> SearchAsync(MetadataQuery query, CancellationToken cancellationToken)
    {
        var request = CreateRequest(query);
        if (request is null) return [];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, request.Value.Uri);
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new MetadataProviderException(MetadataProviderError.Configuration, 404);
            if (!response.IsSuccessStatusCode)
                throw new MetadataProviderException(response.StatusCode == HttpStatusCode.TooManyRequests
                    ? MetadataProviderError.RateLimited : MetadataProviderError.Http, (int)response.StatusCode);
            if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
                throw InvalidResponse();
            var bytes = await BoundedResponse.ReadAsync(response.Content, MaximumResponseBytes, timeout.Token).ConfigureAwait(false);
            var payload = JsonSerializer.Deserialize<Lookup>(bytes, JsonOptions);
            if (payload is not { Schema: 1, Candidates.Length: <= MaximumCandidates }) throw InvalidResponse();

            var results = new List<MetadataCandidate>();
            var keys = new HashSet<(string Id, int Disc)>();
            foreach (var album in payload.Candidates)
            {
                timeout.Token.ThrowIfCancellationRequested();
                if (album is null || !MatchesRequest(album, request.Value.DiscId, request.Value.Barcode, request.Value.Catalog, request.Value.Lengths))
                    throw InvalidResponse();
                var candidate = Map(album);
                if (!keys.Add((album.Id!, album.DiscNumber))) throw InvalidResponse();
                results.Add(candidate);
            }
            return results;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new MetadataProviderException(MetadataProviderError.Timeout); }
        catch (HttpRequestException) { throw new MetadataProviderException(MetadataProviderError.Network); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException) { throw InvalidResponse(); }
    }

    private (Uri Uri, string? DiscId, string? Barcode, string? Catalog, long[]? Lengths)? CreateRequest(MetadataQuery query)
    {
        if (!ValidBaseUrl(baseUrl)) throw new MetadataProviderException(MetadataProviderError.Configuration);
        var discId = query.Toc is null ? null : DiscIdentifiers.MusicBrainz(query.Toc);
        var barcode = query.Barcode?.Normalize(System.Text.NormalizationForm.FormKC).Trim();
        var catalog = query.CatalogNumber?.Trim();
        if (barcode is not null && (barcode.Length is < 8 or > 14 || !barcode.All(char.IsAsciiDigit)) ||
            catalog is not null && (catalog.Length is < 1 or > 64 || catalog.Any(char.IsControl) || CatalogKey(catalog).Length == 0))
            throw new MetadataProviderException(MetadataProviderError.Configuration);
        var lengths = query.Toc is { } toc && toc.Tracks[0].Number == 1
            ? Enumerable.Range(0, toc.Tracks.Length).Select(toc.TrackDurationMilliseconds).ToArray() : null;
        if (lengths?.Any(length => length is < 1 or > 6_000_000) == true) lengths = null;
        var args = new List<string>(4);
        if (discId is not null) args.Add("musicbrainz_disc_id=" + Uri.EscapeDataString(discId));
        if (barcode is not null) args.Add("jan=" + Uri.EscapeDataString(barcode));
        if (catalog is not null) args.Add("catalog_number=" + Uri.EscapeDataString(catalog));
        if (lengths is not null) args.Add("track_lengths_ms=" + string.Join(',', lengths.Select(length => length.ToString(CultureInfo.InvariantCulture))));
        var uri = new Uri(baseUrl, "/api/v1/disc-lookup?" + string.Join("&", args));
        return args.Count == 0 ? null : (uri, discId, barcode, catalog, lengths);
    }

    public static bool ValidBaseUrl(Uri uri) => uri.IsAbsoluteUri && uri.UserInfo.Length == 0 &&
        (uri.Scheme == Uri.UriSchemeHttps || uri.IsLoopback && uri.Scheme == Uri.UriSchemeHttp);

    private static bool MatchesRequest(Album album, string? discId, string? barcode, string? catalog, long[]? lengths)
    {
        if (album.MatchedBy == "disc_id") return discId is not null && album.MusicBrainzDiscId == discId;
        if (album.MatchedBy == "track_lengths") return lengths is not null && MatchesLengths(album, lengths, requireAll: true);
        if (album.MatchedBy != "identifiers" || barcode is null && catalog is null) return false;
        var janMatches = barcode is not null && album.Jan == barcode;
        var catalogMatches = catalog is not null && MatchesCatalog(album, CatalogKey(catalog));
        return lengths is null
            ? (barcode is null || janMatches) && (catalog is null || catalogMatches)
            : (janMatches || catalogMatches) && MatchesLengths(album, lengths, requireAll: false);
    }

    private static bool MatchesCatalog(Album album, string key) =>
        CatalogKey(album.CatalogNumber) == key || (album.CatalogNumbers ?? []).Any(number => CatalogKey(number) == key);

    private static bool MatchesLengths(Album album, long[] lengths, bool requireAll) =>
        album.Tracks is { } tracks && tracks.Length == lengths.Length && tracks.All(track =>
            track is not null && track.Number >= 1 && track.Number <= lengths.Length &&
            (track.LengthMilliseconds is int duration ? Math.Abs(duration - lengths[track.Number - 1]) <= 2000 : !requireAll));

    private static string CatalogKey(string? value) => string.Concat((value ?? "").Normalize(System.Text.NormalizationForm.FormKC)
        .Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant();

    private MetadataCandidate Map(Album album)
    {
        if (album.Id is not { Length: > 0 and <= 64 } id || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
            Clean(album.Title) is not { } title || album.DiscNumber is < 1 or > 99 || album.DiscCount < album.DiscNumber ||
            album.DiscCount > 99 || album.CatalogNumbers is { Length: > 32 } ||
            album.Tracks is not { Length: >= 1 and <= 99 } tracks ||
            tracks.Any(track => track is null || track.Number is < 1 or > 99 || Clean(track.Title) is null ||
                track.LengthMilliseconds is < 1 or > 6_000_000) ||
            tracks.Select(track => track!.Number).Distinct().Count() != tracks.Length) throw InvalidResponse();
        var fields = ImmutableDictionary.CreateBuilder<FieldKey, string>();
        void Add(MetadataField field, string? value, int? number = null)
        { if (Clean(value) is { } text) fields.Add(new(field, number), text); }
        Add(MetadataField.AlbumTitle, title);
        Add(MetadataField.AlbumArtist, album.Artist);
        Add(MetadataField.AlbumSort, album.TitleSort);
        if (Clean(album.Artist) is not null) Add(MetadataField.AlbumArtistSort, album.ArtistSort);
        Add(MetadataField.ReleaseDate, album.ReleaseDate);
        Add(MetadataField.Genre, album.Genre);
        Add(MetadataField.Barcode, album.Jan);
        Add(MetadataField.CatalogNumber, album.CatalogNumber);
        Add(MetadataField.Label, album.Label);
        Add(MetadataField.MediaFormat, "CD");
        Add(MetadataField.DiscNumber, FormattableString.Invariant($"{album.DiscNumber}/{album.DiscCount}"));
        var releaseTracks = tracks.OrderBy(track => track!.Number).Select(entry =>
        {
            var track = entry!;
            var number = track.Number;
            Add(MetadataField.TrackTitle, track.Title, number);
            Add(MetadataField.TrackArtist, track.Artist, number);
            Add(MetadataField.TitleSort, track.TitleSort, number);
            if (Clean(track.Artist) is not null) Add(MetadataField.ArtistSort, track.ArtistSort, number);
            if (Clean(track.Composer) is not null) Add(MetadataField.ComposerSort, track.ComposerSort, number);
            Add(MetadataField.TrackGenre, track.Genre, number);
            Add(MetadataField.TrackLength, track.LengthMilliseconds?.ToString(CultureInfo.InvariantCulture), number);
            Add(MetadataField.Isrc, track.Isrc, number);
            var credits = ImmutableArray.CreateBuilder<TrackCredit>();
            void Credit(MetadataField field, string role, string? name)
            {
                Add(field, name, number);
                if (Clean(name) is { } text) credits.Add(new(role, text, null, null, null, []));
            }
            Credit(MetadataField.Lyricist, "lyricist", track.Lyricist);
            Credit(MetadataField.Composer, "composer", track.Composer);
            Credit(MetadataField.Arranger, "arranger", track.Arranger);
            return new ReleaseTrack(number, number.ToString(CultureInfo.InvariantCulture), Clean(track.Title), null,
                track.LengthMilliseconds, Artists(track.Artist, track.ArtistSort), credits.ToImmutable())
                { Genre = Clean(track.Genre), Isrc = Clean(track.Isrc) };
        }).ToImmutableArray();
        var recordUri = new Uri(baseUrl, $"/albums/{id}/");
        return new(Guid.NewGuid(), new(MetadataProviderIds.CdInfoMaster, id, recordUri, DateTimeOffset.UtcNow), fields.ToImmutable())
        {
            MatchKind = album.MatchedBy == "disc_id" ? MetadataMatchKind.ExactDiscId :
                album.MatchedBy == "track_lengths" ? MetadataMatchKind.FuzzyToc : MetadataMatchKind.ExactProductIdentifier,
            Release = new(id, null, title, Artists(album.Artist, album.ArtistSort), Clean(album.ReleaseDate), null, Clean(album.Jan),
                [new(Clean(album.Label), Clean(album.CatalogNumber))], Clean(album.Edition), null, album.DiscNumber, album.DiscCount,
                null, "CD", releaseTracks.Length, releaseTracks)
        };
    }

    private static string? Clean(string? text) => text?.Trim() is { Length: > 0 and <= 4096 } value && !value.Contains('\0') ? value : null;
    private static ImmutableArray<ArtistCredit> Artists(string? name, string? sort) =>
        Clean(name) is { } value ? [new(null, value, Clean(sort), "")] : [];
    private static MetadataProviderException InvalidResponse() => new(MetadataProviderError.InvalidResponse);
    private sealed record Lookup(int Schema, Album?[]? Candidates);
    private sealed record Album(string? Id, string? MatchedBy, [property: JsonPropertyName("musicbrainz_disc_id")] string? MusicBrainzDiscId,
        int DiscNumber, int DiscCount,
        string? Title, string? Artist, string? ArtistSort, string? ReleaseDate, string? Jan, string? CatalogNumber, string?[]? CatalogNumbers, string? Label,
        string? Genre, string? Edition, Track?[]? Tracks, string? TitleSort);
    private sealed record Track(int Number, string? Title, string? Artist, string? ArtistSort, int? LengthMilliseconds,
        string? Genre, string? Isrc, string? Lyricist, string? Composer, string? Arranger, string? TitleSort, string? ComposerSort);
}
