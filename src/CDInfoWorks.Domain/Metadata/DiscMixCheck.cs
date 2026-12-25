using System.Text;
using System.Text.RegularExpressions;

namespace CDInfoWorks.Domain.Metadata;

/// <summary>
/// Some series press the same songs once per singer, so different CDs share a Disc ID (Gracenote has the same problem).
/// This spots candidates whose artist or title is too different to be another spelling of the same CD.
/// It prefers silence: names in different scripts ("最上静香", "Shizuka Mogami") are not compared.
/// </summary>
public static class DiscMixCheck
{
    public sealed record Variant(string Value, IReadOnlyList<MetadataCandidate> Candidates);

    private static readonly Regex Separator = new(@"[()\[\]{}<>〈〉《》【】「」『』〔〕;,、/&+×|]|\b(?:CV|VO|VOCALS?|FEAT|FEATURING|FT|WITH|AND)\b[.:]?",
        RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Various = new(StringComparer.Ordinal)
        { "VARIOUSARTISTS", "VARIOUS", "VA", "オムニバス", "ヴァリアスアーティスト", "ヴァリアスアーティスツ", "群星" };

    /// <summary>The values that look like different CDs, or nothing when all candidates may be the same one.</summary>
    public static IReadOnlyList<Variant> Find(IEnumerable<MetadataCandidate> candidates)
    {
        var all = candidates.ToArray();
        var artists = Variants(all, MetadataField.AlbumArtist, DifferentArtists);
        return artists.Count > 1 ? artists : Variants(all, MetadataField.AlbumTitle, DifferentTitles) is { Count: > 1 } titles ? titles : [];
    }

    private static List<Variant> Variants(MetadataCandidate[] candidates, MetadataField field, Func<string, string, bool> different)
    {
        var groups = new List<(string Value, List<MetadataCandidate> Members)>();
        foreach (var candidate in candidates)
        {
            if (candidate.Fields.GetValueOrDefault(new(field)) is not { } value || string.IsNullOrWhiteSpace(value)) continue;
            var group = groups.FirstOrDefault(entry => entry.Members.Any(member => !different(member.Fields[new(field)], value)));
            if (group.Members is null) groups.Add((value, [candidate]));
            else group.Members.Add(candidate);
        }
        return groups.Select(group => new Variant(group.Value, group.Members)).ToList();
    }

    public static bool DifferentArtists(string first, string second)
    {
        var a = Names(first);
        var b = Names(second);
        if (a.Concat(b).Any(name => Various.Contains(Letters(name)))) return false;
        var comparable = false;
        foreach (var left in a)
            foreach (var right in b)
            {
                if (HasCjk(left) != HasCjk(right)) continue;
                comparable = true;
                if (SameName(left, right)) return false;
            }
        return comparable;
    }

    public static bool DifferentTitles(string first, string second)
    {
        if (HasCjk(first) != HasCjk(second)) return false;
        var a = Letters(Normalize(first));
        var b = Letters(Normalize(second));
        if (a.Length < 2 || b.Length < 2 || a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal)) return false;
        var pairs = Pairs(a);
        var others = Pairs(b);
        return 2.0 * pairs.Intersect(others).Count() / (pairs.Count + others.Count) < 0.25;
    }

    private static string[] Names(string value) =>
        Separator.Split(Normalize(value)).Where(name => Letters(name).Length > 0).ToArray();

    private static bool SameName(string first, string second)
    {
        var a = Letters(first);
        var b = Letters(second);
        if (a == b) return true;
        if (a.Length >= 2 && b.Contains(a, StringComparison.Ordinal) || b.Length >= 2 && a.Contains(b, StringComparison.Ordinal)) return true;
        // "Shizuka Mogami" and "Mogami Shizuka", or one word spelled the same.
        return !HasCjk(first) && Words(first).Intersect(Words(second)).Any();
    }

    private static IEnumerable<string> Words(string name) => name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .Select(Letters).Where(word => word.Length > 2 && word != "THE");

    private static HashSet<string> Pairs(string text) => Enumerable.Range(0, text.Length - 1).Select(i => text.Substring(i, 2)).ToHashSet();
    private static string Normalize(string value) => value.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
    private static string Letters(string value) => string.Concat(value.Where(char.IsLetterOrDigit));
    private static bool HasCjk(string value) => value.Any(c => c is >= '\u3040' and <= '\u30FF' or >= '\u3400' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7AF');
}
