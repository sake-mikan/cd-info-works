using System.Collections.Immutable;
using System.Text.Json;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Infrastructure.Metadata.MusicBrainz;

public static class MusicBrainzMapper
{
    public sealed record LookupRelease(string Id, ImmutableArray<int> MatchingMedia);

    public static IReadOnlyList<LookupRelease> ReadLookup(JsonElement root, string discId)
    {
        if (Text(root, "id") != discId) throw MusicBrainzProvider.InvalidResponse();
        var releases = Array(root, "releases", required: true);
        var result = new List<LookupRelease>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var release in releases)
        {
            var id = Id(release, "id", required: true)!;
            if (!ids.Add(id)) throw MusicBrainzProvider.InvalidResponse();
            result.Add(new(id, Array(release, "media")
                .Where(m => Matches(m, discId)).Select(m => Position(m)).ToImmutableArray()));
        }
        return result;
    }

    public static IReadOnlyList<MetadataCandidate> MapRelease(JsonElement root, string releaseId, string discId,
        ImmutableArray<int> matchingMedia, DateTimeOffset retrievedAt)
    {
        if (!string.Equals(Id(root, "id", true), releaseId, StringComparison.OrdinalIgnoreCase))
            throw MusicBrainzProvider.InvalidResponse();
        var title = Text(root, "title") ?? throw MusicBrainzProvider.InvalidResponse();
        var artists = Artists(root);
        var labels = Array(root, "label-info").Select(l => new LabelMetadata(
            Text(Object(l, "label"), "name"), Text(l, "catalog-number"))).ToImmutableArray();
        var media = Array(root, "media", true);
        if (media.Select(Position).Distinct().Count() != media.Length) throw MusicBrainzProvider.InvalidResponse();
        var candidates = new List<MetadataCandidate>();
        foreach (var medium in media)
        {
            var position = Position(medium);
            var discs = Property(medium, "discs");
            if (!(discs.ValueKind == JsonValueKind.Undefined ? matchingMedia.Contains(position) : Matches(medium, discId))) continue;
            var tracks = Array(medium, "tracks").Select(MapTrack).OrderBy(t => t.Position).ToImmutableArray();
            if (tracks.Select(t => t.Position).Distinct().Count() != tracks.Length) throw MusicBrainzProvider.InvalidResponse();
            var trackCount = Integer(medium, "track-count");
            if (trackCount is < 0 || (tracks.Length > 0 && trackCount is not null && trackCount != tracks.Length))
                throw MusicBrainzProvider.InvalidResponse();
            var detail = new ReleaseMetadata(releaseId, Id(Object(root, "release-group"), "id"), title, artists,
                Text(root, "date"), Text(root, "country"), Text(root, "barcode"), labels,
                Text(root, "disambiguation"), Text(root, "status"), position, media.Length,
                Text(medium, "title"), Text(medium, "format"), trackCount, tracks);
            var fields = ImmutableDictionary.CreateBuilder<FieldKey, string>();
            void Add(MetadataField field, string? value, int? track = null)
            { if (!string.IsNullOrWhiteSpace(value)) fields[new(field, track)] = value; }
            Add(MetadataField.AlbumTitle, title);
            Add(MetadataField.AlbumArtist, ArtistText(artists));
            Add(MetadataField.ReleaseDate, detail.Date);
            Add(MetadataField.Genre, Genres(root) ?? Genres(Object(root, "release-group")));
            Add(MetadataField.Barcode, detail.Barcode);
            // Retain multiple label/catalog associations in Release; never choose one arbitrarily.
            var catalogs = labels.Select(l => l.CatalogNumber).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToArray();
            if (catalogs.Length == 1) Add(MetadataField.CatalogNumber, catalogs[0]);
            foreach (var track in tracks)
            {
                Add(MetadataField.TrackTitle, track.Title, track.Position);
                Add(MetadataField.TrackArtist, ArtistText(track.Artists), track.Position);
                Add(MetadataField.TrackGenre, track.Genre, track.Position);
                Add(MetadataField.Isrc, track.Isrc, track.Position);
            }
            candidates.Add(new MetadataCandidate(Guid.NewGuid(), new(MetadataProviderIds.MusicBrainz, releaseId,
                new Uri("https://musicbrainz.org/release/" + releaseId), retrievedAt), fields.ToImmutable())
            { MatchKind = MetadataMatchKind.ExactDiscId, Release = detail });
        }
        if (candidates.Count == 0) throw MusicBrainzProvider.InvalidResponse();
        return candidates;
    }

    public static string ArtistText(ImmutableArray<ArtistCredit> credits) =>
        string.Concat(credits.Select(a => a.Name + a.JoinPhrase));

    private static ReleaseTrack MapTrack(JsonElement track)
    {
        var position = Position(track);
        if (position > 99) throw MusicBrainzProvider.InvalidResponse();
        var recording = Object(track, "recording");
        var artists = Artists(track);
        if (artists.Length == 0) artists = Artists(recording);
        var length = Integer(track, "length") ?? Integer(recording, "length");
        if (length is < 0) throw MusicBrainzProvider.InvalidResponse();
        var credits = ImmutableArray.CreateBuilder<TrackCredit>();
        void ReadCredits(JsonElement entity, string? workId)
        {
            foreach (var rel in Array(entity, "relations"))
            {
                var artist = Object(rel, "artist");
                var name = Text(artist, "name");
                var role = Text(rel, "type");
                if (name is not null && role is not null)
                    credits.Add(new(role, name, Id(artist, "id"), workId, Text(rel, "direction"),
                        Array(rel, "attributes").Select(StringValue).ToImmutableArray()));
            }
        }
        ReadCredits(recording, null);
        foreach (var rel in Array(recording, "relations"))
        {
            var work = Object(rel, "work");
            ReadCredits(work, Id(work, "id"));
        }
        return new(position, Text(track, "number"), Text(track, "title") ?? Text(recording, "title"),
            Id(recording, "id"), length, artists, credits.ToImmutable())
        {
            Genre = Genres(recording),
            Isrc = Join(Array(recording, "isrcs").Select(StringValue))
        };
    }

    private static string? Genres(JsonElement entity) => Join(Array(entity, "genres").Select(g => Text(g, "name")));

    private static string? Join(IEnumerable<string?> values)
    {
        var text = string.Join(", ", values.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct().Order(StringComparer.Ordinal));
        return text.Length == 0 ? null : text;
    }

    private static ImmutableArray<ArtistCredit> Artists(JsonElement entity) => Array(entity, "artist-credit").Select(c =>
    {
        var artist = Object(c, "artist");
        var name = Text(c, "name") ?? Text(artist, "name") ?? throw MusicBrainzProvider.InvalidResponse();
        return new ArtistCredit(Id(artist, "id"), name, Text(artist, "sort-name"), Text(c, "joinphrase") ?? "");
    }).ToImmutableArray();

    private static bool Matches(JsonElement medium, string discId) => Array(medium, "discs").Any(d => Text(d, "id") == discId);
    private static int Position(JsonElement entity) => Integer(entity, "position") is int p && p > 0 ? p : throw MusicBrainzProvider.InvalidResponse();
    private static string? Id(JsonElement entity, string name, bool required = false)
    {
        var value = Text(entity, name);
        if (value is null && !required) return null;
        if (!Guid.TryParseExact(value, "D", out _)) throw MusicBrainzProvider.InvalidResponse();
        return value;
    }
    private static JsonElement Property(JsonElement entity, string name)
    {
        if (entity.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return default;
        if (entity.ValueKind != JsonValueKind.Object) throw MusicBrainzProvider.InvalidResponse();
        return entity.TryGetProperty(name, out var value) ? value : default;
    }
    private static JsonElement Object(JsonElement entity, string name)
    {
        var value = Property(entity, name);
        if (value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null or JsonValueKind.Undefined))
            throw MusicBrainzProvider.InvalidResponse();
        return value;
    }
    private static JsonElement[] Array(JsonElement entity, string name, bool required = false)
    {
        var value = Property(entity, name);
        if (!required && value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return [];
        if (value.ValueKind != JsonValueKind.Array) throw MusicBrainzProvider.InvalidResponse();
        return value.EnumerateArray().ToArray();
    }
    private static string StringValue(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not string text || text.Length > 8192)
            throw MusicBrainzProvider.InvalidResponse();
        return text;
    }
    private static string? Text(JsonElement entity, string name)
    {
        var value = Property(entity, name);
        return value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : StringValue(value);
    }
    private static int? Integer(JsonElement entity, string name)
    {
        var value = Property(entity, name);
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number)) throw MusicBrainzProvider.InvalidResponse();
        return number;
    }
}
