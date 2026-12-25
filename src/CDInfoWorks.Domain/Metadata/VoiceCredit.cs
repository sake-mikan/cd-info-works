using System.Text;
using System.Text.RegularExpressions;

namespace CDInfoWorks.Domain.Metadata;

public enum VoiceCreditSaving { AsSource, Add, Remove }

/// <summary>
/// Character songs credit "Character (CV.Actor)" in some sources (MusicBrainz, freedb) and "Character (Actor)" in others
/// (CD Info Master, Gracenote). Only a marker that starts a name inside brackets counts.
/// </summary>
public static class VoiceCredit
{
    public const string Prefix = "CV.";
    private const string Open = @"(\[{<（［｛〔【〈《＜";
    private const string Close = @")\]}>）］｝〕】〉》＞";
    private const string Between = @",，、/／;；&＆+＋";
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;

    // "CV" needs a mark, a space or a non-Latin name after it, so that a name such as "(CVS)" is left alone.
    private static readonly Regex Marker = new(
        $@"(?<=[{Open}]\s*|[{Open}][^{Close}]*[{Between}]\s*)[CＣ][.．]?[VＶ](?:\s*[.．:：・･]\s*|\s+|(?![A-Z0-9Ａ-Ｚ０-９]))(?=[^\s{Open}{Close}{Between}.．:：])", Options);
    private static readonly Regex Bracket = new($@"(?<=[{Open}])[^{Open}{Close}]+(?=[{Close}])", Options);
    private static readonly Regex Name = new($@"[^\s{Between}](?:[^{Between}]*[^\s{Between}])?", Options);

    public static bool AppliesTo(MetadataField field) => field is MetadataField.AlbumArtist or MetadataField.TrackArtist
        or MetadataField.AlbumArtistSort or MetadataField.ArtistSort;

    public static string Remove(string value) => Marker.Replace(value, "");

    /// <summary>
    /// The names the candidates credit as voice actors. True when the name itself carries the marker, false when it only
    /// follows one, as B does in "(CV.A, B)".
    /// </summary>
    public static IReadOnlyDictionary<string, bool> Actors(IEnumerable<MetadataCandidate> candidates)
    {
        var actors = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var (key, value) in candidates.SelectMany(candidate => candidate.Fields))
        {
            if (!AppliesTo(key.Field)) continue;
            var text = Marker.Replace(value, Prefix);
            foreach (Match bracket in Bracket.Matches(text))
            {
                if (!bracket.Value.TrimStart().StartsWith(Prefix, StringComparison.Ordinal)) continue;
                foreach (Match name in Name.Matches(bracket.Value))
                {
                    var marked = name.Value.StartsWith(Prefix, StringComparison.Ordinal);
                    var id = Id(marked ? name.Value[Prefix.Length..] : name.Value);
                    actors[id] = marked || actors.GetValueOrDefault(id);
                }
            }
        }
        return actors;
    }

    /// <summary>
    /// Writes every marker as "CV." and adds it to names known to be voice actors. Brackets also hold units and companies,
    /// so a name no candidate credits as a voice actor stays as it is.
    /// </summary>
    public static string Add(string value, IReadOnlyDictionary<string, bool> actors) =>
        Bracket.Replace(Marker.Replace(value, Prefix), bracket =>
        {
            if (bracket.Value.Contains(Prefix, StringComparison.Ordinal)) return bracket.Value;
            var names = Name.Matches(bracket.Value);
            if (names.Count == 0 || names.Any(name => !actors.ContainsKey(Id(name.Value)))) return bracket.Value;
            var first = names[0].Index;
            return Name.Replace(bracket.Value, name => name.Index == first || actors[Id(name.Value)] ? Prefix + name.Value : name.Value);
        });

    private static string Id(string name) =>
        string.Concat(name.Normalize(NormalizationForm.FormKC).Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
}
