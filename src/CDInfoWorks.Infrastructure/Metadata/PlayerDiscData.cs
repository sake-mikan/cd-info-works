using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Infrastructure.Metadata;

/// <summary>Reads the per-disc text records written by Player 2.4.</summary>
public static class PlayerDiscData
{
    public const string ProviderId = "player-discdata";
    private const int MaximumFileBytes = 256 * 1024;

    public static string? DiscId(DiscToc? toc) => toc is { LeadOutLba: <= 450_000 } &&
        toc.Tracks[0] is { Number: 1, StartLba: >= -150 } &&
        toc.Tracks.All(track => track.Kind == TrackKind.Audio) ? DiscIdentifiers.Freedb(toc) : null;

    public static string DiscFile(string root, string discId) => Path.Combine(root, "discdata", discId + ".cdb");
    public static string GenreFile(string root) => Path.Combine(root, "genres.ini");

    public static async Task<MetadataCandidate?> FindAsync(string root, DiscToc toc, CancellationToken token)
    {
        if (DiscId(toc) is not { } discId) return null;
        var path = DiscFile(root, discId);
        var document = await ReadTextAsync(path, token).ConfigureAwait(false);
        if (document is null) return null;
        using var reader = new StringReader(document);
        if (reader.ReadLine() != "# Disc information file for Player v2.4") return null;
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            var equals = line.IndexOf('=');
            if (equals > 0 && line[0] != '#' && !values.TryAdd(line[..equals].Trim(), line[(equals + 1)..].Trim()))
                return null;
        }

        string? Get(string key) => values.TryGetValue(key, out var value) && value.Length != 0 ? value : null;
        if (!string.Equals(Get("DISCID"), discId, StringComparison.OrdinalIgnoreCase) ||
            ReadFrames(Get("DLENGTH")) is not long absoluteLeadOut ||
            Get("TRACKS") is not { } tracks || Get("DTITLE") is not { } title) return null;
        var savedLeadOut = absoluteLeadOut - 150;
        // Some Player records put the disc end one frame before the drive's lead-out.
        // Require the same saved end for the final track and keep every earlier boundary exact.
        if ((savedLeadOut != toc.LeadOutLba && savedLeadOut != toc.LeadOutLba - 1L) ||
            savedLeadOut <= toc.Tracks[^1].StartLba) return null;
        var trackNumbers = tracks.Split(',', StringSplitOptions.TrimEntries);
        if (!trackNumbers.SequenceEqual(toc.Tracks.Select(track => track.Number.ToString(CultureInfo.InvariantCulture)))) return null;
        for (var i = 0; i < toc.Tracks.Length; i++)
        {
            var end = i + 1 < toc.Tracks.Length ? toc.Tracks[i + 1].StartLba : savedLeadOut;
            if (ReadFrames(Get("TLENGTH" + trackNumbers[i])) != end - toc.Tracks[i].StartLba) return null;
        }

        var genres = await ReadGenresAsync(GenreFile(root), token).ConfigureAwait(false);
        string? Genre(string first, string second)
        {
            var labels = new[] { first, second }.Select(key => Get(key)).OfType<string>()
                .Select(id => genres.GetValueOrDefault(id)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);
            var joined = string.Join(", ", labels);
            return joined.Length == 0 ? null : joined;
        }

        var year = Get("DYEAR");
        if (year is not { Length: 4 } || !year.All(char.IsAsciiDigit) || year == "0000") year = null;
        var artist = Get("DARTIST");
        var label = Get("DLABEL");
        var notes = Get("DNOTES");
        var catalog = notes is not null && Regex.IsMatch(notes, @"\A[A-Za-z][A-Za-z0-9]{1,9}-[0-9]{1,10}[A-Za-z]?\z") ? notes : null;
        var inheritedArtist = Get("DCOMP") == "0" ? artist : null;
        var fields = ImmutableDictionary.CreateBuilder<FieldKey, string>();
        void Add(MetadataField field, string? value, int? track = null)
        {
            if (value is not null) fields.Add(new(field, track), value);
        }
        Add(MetadataField.AlbumTitle, title);
        Add(MetadataField.AlbumArtist, artist);
        Add(MetadataField.ReleaseYear, year);
        Add(MetadataField.Genre, Genre("DGENRE1", "DGENRE2"));
        Add(MetadataField.Label, label);
        Add(MetadataField.CatalogNumber, catalog);
        var releaseTracks = toc.Tracks.Select(track =>
        {
            var number = track.Number.ToString(CultureInfo.InvariantCulture);
            var trackTitle = Get("TTITLE" + number);
            var trackArtist = Get("TARTIST" + number) ?? inheritedArtist;
            var genre = Genre("TGENRE1" + number, "TGENRE2" + number);
            Add(MetadataField.TrackTitle, trackTitle, track.Number);
            Add(MetadataField.TrackArtist, trackArtist, track.Number);
            Add(MetadataField.TrackGenre, genre, track.Number);
            var length = int.Parse(Get("TLENGTH" + number)!, CultureInfo.InvariantCulture);
            return new ReleaseTrack(track.Number, number, trackTitle, null, length,
                trackArtist is null ? [] : [new(null, trackArtist, null, "")], []) { Genre = genre };
        }).ToImmutableArray();

        return new MetadataCandidate(Guid.NewGuid(), new(ProviderId, discId, new Uri(Path.GetFullPath(path)), DateTimeOffset.UtcNow),
            fields.ToImmutable())
        {
            MatchKind = savedLeadOut == toc.LeadOutLba ? MetadataMatchKind.ExactDiscId : MetadataMatchKind.FuzzyToc,
            Release = new(discId, null, title, artist is null ? [] : [new(null, artist, null, "")],
                year, null, null, label is null && catalog is null ? [] : [new(label, catalog)], null, null, 1, 1, null, "CD", toc.Tracks.Length, releaseTracks)
        };
    }

    private static long? ReadFrames(string? text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds)
            ? (milliseconds * 75L + 500) / 1000 : null;

    private static async Task<Dictionary<string, string>> ReadGenresAsync(string path, CancellationToken token)
    {
        var genres = new Dictionary<string, string>(StringComparer.Ordinal);
        var text = await ReadTextAsync(path, token).ConfigureAwait(false);
        if (text is null) return genres;
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            var parts = line.Split('\t', 3, StringSplitOptions.TrimEntries);
            if (parts is [var id, _, { Length: > 0 } label] && id.Length > 0 && id.All(char.IsAsciiDigit))
                genres.TryAdd(id, label);
        }
        return genres;
    }

    private static async Task<string?> ReadTextAsync(string path, CancellationToken token)
    {
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (file.Length is 0 or > MaximumFileBytes) return null;
            var bytes = new byte[(int)file.Length];
            await file.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            return CdPlayerIni.DecodeLegacyText(bytes);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }
}
