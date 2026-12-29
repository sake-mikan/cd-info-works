using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CDInfoWorks.Domain.Metadata;

public static class MetadataComparison
{
    // Names are joined with ", " (CD Info Master's rule); older sources and tags used "; ", " / " or "、".
    // Only comparison keys treat these as separators: a stored value is never split, because names such as
    // "グシミヤギ ヒデユキ (Hifumi,inc.)" or "Team.Luna (近藤玲奈, 菅沼千紗)" contain commas themselves.
    private static readonly Regex NameSeparator = new(@"\s*;\s*|,\s+|\s+/\s+|、", RegexOptions.CultureInvariant);

    // Sources write "Song A / Song B" and "Song A/Song B" for the same title. NFKC has already made "／" a "/".
    private static readonly Regex TitleSlash = new(@"\s*/\s*", RegexOptions.CultureInvariant);

    public static bool IsNameList(MetadataField field) => field is MetadataField.AlbumArtist or MetadataField.TrackArtist
        or MetadataField.Lyricist or MetadataField.Composer or MetadataField.Arranger or MetadataField.Label
        or MetadataField.AlbumArtistSort or MetadataField.ArtistSort or MetadataField.ComposerSort;

    public static string Key(MetadataField field, string value) => Key(field, value, ignoreNameOrder: true);

    public static string Key(MetadataField field, string value, bool ignoreNameOrder, bool ignoreVoiceCredit = false)
    {
        if (GenreNames.IsGenre(field)) return GenreNames.ComparisonKey(value);
        var normalized = value.Normalize(NormalizationForm.FormKC)
            .Replace('‐', '-').Replace('‑', '-').Replace('’', '\'').Replace('‘', '\'')
            .Replace('“', '"').Replace('”', '"');
        if (field is MetadataField.CatalogNumber or MetadataField.Isrc or MetadataField.Barcode)
            return string.Concat(normalized.Where(c => !char.IsWhiteSpace(c) && c != '-')).ToUpperInvariant();
        if (ignoreVoiceCredit && VoiceCredit.AppliesTo(field)) normalized = VoiceCredit.Remove(normalized);
        if (IsNameList(field))
        {
            var names = NameSeparator.Split(normalized).Select(Words).Where(name => name.Length > 0);
            return string.Join((char)0x1F, ignoreNameOrder ? names.Order(StringComparer.Ordinal) : names);
        }
        if (field is MetadataField.AlbumTitle or MetadataField.TrackTitle or MetadataField.AlbumSort or MetadataField.TitleSort)
            normalized = TitleSlash.Replace(normalized, "/");
        return Words(normalized);
    }

    private static string Words(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    public static MetadataCandidate WithComparableFields(MetadataCandidate candidate)
    {
        var fields = candidate.Fields.ToBuilder();
        void Add(MetadataField field, string? text, int? number = null)
        {
            if (!string.IsNullOrWhiteSpace(text)) fields.TryAdd(new(field, number), text);
        }
        var release = candidate.Release;
        if (release is not null)
        {
            Add(MetadataField.AlbumTitle, release.Title);
            Add(MetadataField.AlbumArtist, ArtistText(release.Artists));
            Add(MetadataField.ReleaseDate, release.Date);
            Add(MetadataField.ReleaseCountry, release.Country);
            Add(MetadataField.Barcode, release.Barcode);
            Add(MetadataField.MediaFormat, release.Format);
            Add(MetadataField.Label, Join(release.Labels.Select(label => label.Name)));
            if (release.MediumPosition > 0 && release.MediumCount > 0)
                Add(MetadataField.DiscNumber, FormattableString.Invariant($"{release.MediumPosition}/{release.MediumCount}"));
            foreach (var track in release.Tracks)
            {
                var number = track.Position;
                Add(MetadataField.TrackTitle, track.Title, number);
                Add(MetadataField.TrackArtist, ArtistText(track.Artists), number);
                Add(MetadataField.TrackGenre, track.Genre, number);
                Add(MetadataField.TrackGenre, fields.GetValueOrDefault(new(MetadataField.Genre)), number);
                Add(MetadataField.Isrc, track.Isrc, number);
                Add(MetadataField.TrackLength, track.LengthMilliseconds?.ToString(CultureInfo.InvariantCulture), number);
                Add(MetadataField.Lyricist, Credits(track, "lyricist"), number);
                Add(MetadataField.Composer, Credits(track, "composer"), number);
                Add(MetadataField.Arranger, Credits(track, "arranger"), number);
            }
        }
        if (Year(fields.GetValueOrDefault(new(MetadataField.ReleaseDate))) is { } year)
            Add(MetadataField.ReleaseYear, year);
        return candidate with { Fields = fields.ToImmutable() };
    }

    public static string? Year(string? date) => date is { Length: >= 4 } &&
        date.Take(4).All(char.IsAsciiDigit) ? date[..4] : null;

    public static MetadataCandidate? UnambiguousMusicBrainzRelease(IEnumerable<MetadataCandidate> candidates)
    {
        var matches = candidates.Where(c => c.Source.ProviderId == MetadataProviderIds.MusicBrainz &&
            c.MatchKind == MetadataMatchKind.ExactDiscId).DistinctBy(c => c.Source.RecordId).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static string ArtistText(IEnumerable<ArtistCredit> artists) =>
        string.Concat(artists.Select(a => a.Name + a.JoinPhrase));

    private static string Credits(ReleaseTrack track, string role) => Join(track.Credits
        .Where(c => c.Role == role || role == "arranger" && c.Role is ("instrument arranger" or "vocal arranger" or "orchestrator"))
        .Select(c => c.Name));

    // Keeps the source's order, as CD Info Master does.
    public static string JoinNames(IEnumerable<string?> values) =>
        string.Join(", ", values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).Distinct(StringComparer.Ordinal));

    private static string Join(IEnumerable<string?> values) => JoinNames(values);
}
