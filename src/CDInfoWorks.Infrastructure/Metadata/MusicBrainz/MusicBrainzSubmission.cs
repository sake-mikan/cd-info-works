using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Infrastructure.Metadata.MusicBrainz;

/// <summary>
/// Builds browser hand-offs to the MusicBrainz website. Nothing is sent by the application itself: the user reviews and
/// submits the edit on musicbrainz.org while signed in with their own account.
/// </summary>
public static partial class MusicBrainzSubmission
{
    public static readonly Uri ReleaseEditorUri = new("https://musicbrainz.org/release/add");
    private const int MaximumValueLength = 1000;

    /// <summary>The space-separated TOC MusicBrainz accepts: first, last, lead-out, then each track offset (LBA + 150).</summary>
    public static string Toc(DiscToc toc)
    {
        ArgumentNullException.ThrowIfNull(toc);
        if (!CanSubmit(toc))
            throw new NotSupportedException("MusicBrainz accepts only audio TOCs that start at track 1.");
        var values = new[] { 1, toc.Tracks[^1].Number, checked(toc.LeadOutLba + 150) }
            .Concat(toc.Tracks.Select(track => checked(track.StartLba + 150)));
        return string.Join(' ', values.Select(value => value.ToString(CultureInfo.InvariantCulture)));
    }

    public static bool CanSubmit(DiscToc? toc) => toc is { Tracks.Length: > 0 and <= 99 } &&
        toc.Tracks[0].Number == 1 && toc.Tracks.All(track => track.Kind == TrackKind.Audio && track.StartLba >= 0) &&
        toc.Tracks.Select((track, index) => track.Number == index + 1).All(ok => ok) &&
        toc.Tracks.Zip(toc.Tracks.Skip(1)).All(pair => pair.Second.StartLba > pair.First.StartLba) &&
        toc.LeadOutLba > toc.Tracks[^1].StartLba && toc.LeadOutLba < int.MaxValue - 150;

    /// <summary>Opens the "attach this disc ID" page, where the user picks an existing release or adds a new one.</summary>
    public static Uri AttachUri(DiscToc toc) =>
        new("https://musicbrainz.org/cdtoc/attach?toc=" + Toc(toc).Replace(' ', '+'));

    /// <summary>Release editor seed fields, following MusicBrainz "Release Editor Seeding".</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> SeedFields(DiscToc toc,
        IReadOnlyDictionary<FieldKey, string> values, string clientName)
    {
        ArgumentNullException.ThrowIfNull(values);
        var fields = new List<KeyValuePair<string, string>>();
        void Add(string name, string? value)
        {
            value = Clean(value);
            if (value is not null) fields.Add(new(name, value));
        }
        string? Get(MetadataField field, int? track = null) => Clean(values.GetValueOrDefault(new(field, track)));

        Add("name", Get(MetadataField.AlbumTitle));
        var albumArtist = Get(MetadataField.AlbumArtist);
        AddArtist("artist_credit", albumArtist);
        if (Get(MetadataField.Barcode) is { } barcode && BarcodePattern().IsMatch(barcode)) Add("barcode", barcode);
        var label = Get(MetadataField.Label);
        var catalog = Get(MetadataField.CatalogNumber);
        if (label is not null || catalog is not null)
        {
            Add("labels.0.name", label);
            Add("labels.0.catalog_number", catalog);
        }
        if ((ParseDate(Get(MetadataField.ReleaseDate)) ?? ParseDate(Get(MetadataField.ReleaseYear))) is { } date)
        {
            Add("events.0.date.year", Number(date.Year));
            Add("events.0.date.month", Number(date.Month));
            Add("events.0.date.day", Number(date.Day));
        }
        if (Get(MetadataField.ReleaseCountry) is { } country && CountryPattern().IsMatch(country)) Add("events.0.country", country);
        Add("mediums.0.format", "CD");
        Add("mediums.0.toc", Toc(toc));
        for (var index = 0; index < toc.Tracks.Length; index++)
        {
            var number = toc.Tracks[index].Number;
            var prefix = FormattableString.Invariant($"mediums.0.track.{index}");
            Add(prefix + ".number", number.ToString(CultureInfo.InvariantCulture));
            Add(prefix + ".name", Get(MetadataField.TrackTitle, number));
            var trackArtist = Get(MetadataField.TrackArtist, number);
            if (trackArtist is not null && !string.Equals(trackArtist, albumArtist, StringComparison.Ordinal))
                AddArtist(prefix + ".artist_credit", trackArtist);
        }
        Add("edit_note", $"Seeded by {clientName}. The TOC was read from the physical disc.");
        return fields;

        void AddArtist(string prefix, string? name)
        {
            // A single credit; the editor lets the user split collaborations and pick the right artist entities.
            Add(prefix + ".names.0.name", name);
            Add(prefix + ".names.0.artist.name", name);
        }
    }

    /// <summary>A local page that posts the seed fields to the MusicBrainz release editor.</summary>
    public static string SeedPage(IReadOnlyList<KeyValuePair<string, string>> fields, string title, string message, string button)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var html = new StringBuilder(4096)
            .Append("<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\">\n")
            .Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; ")
            .Append("script-src 'unsafe-inline'; form-action https://musicbrainz.org\">\n")
            .Append("<meta name=\"referrer\" content=\"no-referrer\">\n<title>").Append(Encode(title)).Append("</title>\n")
            .Append("<style>body{font-family:system-ui,sans-serif;margin:3em;line-height:1.6}</style></head>\n<body>\n<p>")
            .Append(Encode(message)).Append("</p>\n<form id=\"seed\" action=\"").Append(ReleaseEditorUri.AbsoluteUri)
            .Append("\" method=\"post\" accept-charset=\"UTF-8\">\n");
        foreach (var (name, value) in fields)
            html.Append("<input type=\"hidden\" name=\"").Append(Encode(name)).Append("\" value=\"").Append(Encode(value)).Append("\">\n");
        return html.Append("<button type=\"submit\">").Append(Encode(button)).Append("</button>\n</form>\n")
            .Append("<script>document.getElementById('seed').submit();</script>\n</body></html>\n").ToString();
    }

    internal static (int Year, int? Month, int? Day)? ParseDate(string? value)
    {
        if (value is null) return null;
        var match = DatePattern().Match(value);
        if (!match.Success) return null;
        var year = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        int? month = match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : null;
        int? day = match.Groups[3].Success ? int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) : null;
        if (year is < 1000 or > 9999 || month is < 1 or > 12) return null;
        if (day is { } d && (month is null || d < 1 || d > DateTime.DaysInMonth(year, month.Value))) return null;
        return (year, month, day);
    }

    private static string? Number(int? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static string? Clean(string? text)
    {
        if (text is null) return null;
        text = new string(text.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (text.Length == 0) return null;
        return text.Length > MaximumValueLength ? text[..MaximumValueLength] : text;
    }

    private static string Encode(string value) => WebUtility.HtmlEncode(value);

    [GeneratedRegex(@"^\s*(\d{4})(?:[-/.](\d{1,2})(?:[-/.](\d{1,2}))?)?\s*$")]
    private static partial Regex DatePattern();

    [GeneratedRegex(@"^(?:\d{8}|\d{12,14})$")]
    private static partial Regex BarcodePattern();

    [GeneratedRegex(@"^[A-Z]{2}$")]
    private static partial Regex CountryPattern();
}
