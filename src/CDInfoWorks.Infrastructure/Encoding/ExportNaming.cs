using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CDInfoWorks.Domain.Encoding;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Infrastructure.Exporting;

public static partial class ExportNaming
{
    public const string DefaultFolder = "{album}";
    public const string DefaultTrack = "{track:00} - {title}";

    public static string AlbumPath(string template, MetadataCandidate? candidate, AudioFormat format, int total,
        IReadOnlyDictionary<FieldKey, FieldSelection>? selections = null, bool japaneseGenres = true, bool useFullWidthCharacters = false)
    {
        var parts = template.Split(['/', '\\']);
        if (parts.Length is < 1 or > 8 || parts.Any(p => string.IsNullOrWhiteSpace(p) || p.Trim() is "." or ".." || p.Contains(':') &&
            Regex.IsMatch(p, @"\A\s*[A-Za-z]:"))) throw InvalidFolder();
        return Path.Combine(parts.Select(part => Expand(part, candidate, format, null, total, selections, japaneseGenres, useFullWidthCharacters)).ToArray());
    }

    public static string TrackName(string template, MetadataCandidate? candidate, AudioFormat format, int track, int total,
        IReadOnlyDictionary<FieldKey, FieldSelection>? selections = null, bool japaneseGenres = true, bool useFullWidthCharacters = false)
    {
        if (!useFullWidthCharacters && (template.Contains('/') || template.Contains('\\'))) throw InvalidTemplate();
        return Expand(template, candidate, format, track, total, selections, japaneseGenres, useFullWidthCharacters);
    }

    internal static string ResolveParent(string root, string relative)
    {
        if (Path.IsPathRooted(relative)) throw InvalidFolder();
        var parent = root;
        var components = relative.Split(['/', '\\']);
        if (components.Length is < 1 or > 8 || components.Any(p => !FfmpegAlbumExporter.ValidStem(p))) throw InvalidFolder();
        foreach (var segment in components[..^1])
        {
            parent = Path.Combine(parent, segment);
            if ((File.Exists(parent) || Directory.Exists(parent)) && File.GetAttributes(parent).HasFlag(FileAttributes.ReparsePoint))
                throw InvalidFolder();
            Directory.CreateDirectory(parent);
        }
        return parent;
    }

    internal static void ValidateOutputLengths(string root, string albumPath, string staging, IEnumerable<string> files, bool saveLogs)
    {
        if (!OperatingSystem.IsWindows()) return;
        const int maxPath = 259;
        const int collisionSuffixLength = 7; // " (9999)"
        var longestFile = files.Max(file => file.Length);
        var albumFolder = Path.Combine(root, albumPath);
        var longestSavedName = Math.Max(longestFile, saveLogs ? "CDInfoWorks-verification-20000101-000000-00000000000000000000000000000000.txt".Length : 0);
        if (albumFolder.Length + collisionSuffixLength + 1 + longestSavedName > maxPath ||
            staging.Length + 1 + longestFile > maxPath)
            throw new AlbumExportException(ExportError.PathTooLong);
    }

    internal static string Publish(string staging, string parent, string albumName)
    {
        for (var number = 1; number <= 9999; number++)
        {
            var path = Path.Combine(parent, number == 1 ? albumName : FormattableString.Invariant($"{albumName} ({number})"));
            if (Directory.Exists(path) || File.Exists(path)) continue;
            try { Directory.Move(staging, path); return path; }
            catch (IOException) when (Directory.Exists(path) || File.Exists(path)) { }
        }
        throw InvalidFolder();
    }

    private static string Expand(string template, MetadataCandidate? candidate, AudioFormat format, int? track, int total,
        IReadOnlyDictionary<FieldKey, FieldSelection>? selections, bool japaneseGenres, bool useFullWidthCharacters)
    {
        if (template.Length is < 1 or > 240) throw InvalidTemplate();
        var release = candidate?.Release;
        string? Get(MetadataField field, int? number = null) => selections is null
            ? candidate?.Fields.GetValueOrDefault(new(field, number)) : selections.GetValueOrDefault(new(field, number))?.Value;
        var date = Get(MetadataField.ReleaseDate) ?? Get(MetadataField.ReleaseYear);
        var year = Get(MetadataField.ReleaseYear) ?? MetadataComparison.Year(date);
        if (year is not null && MetadataComparison.Year(date) != year) date = year;
        var disc = Get(MetadataField.DiscNumber)?.Split('/');
        var genre = (track is null ? null : Get(MetadataField.TrackGenre, track)) ?? Get(MetadataField.Genre);
        string Number(int value, string padding) => value.ToString(padding.Length == 0 ? "0" : padding, CultureInfo.InvariantCulture);
        if (TokenPattern().Replace(template, "").IndexOfAny(['{', '}']) >= 0) throw InvalidTemplate();
        var expanded = TokenPattern().Replace(template, match =>
        {
            var key = match.Groups[1].Value.ToLowerInvariant();
            var pad = match.Groups[2].Value;
            if (pad.Length != 0 && key is not ("track" or "totaltracks" or "disc" or "totaldiscs")) throw InvalidTemplate();
            var value = key switch
            {
                "album" => Get(MetadataField.AlbumTitle) ?? "Unknown Album",
                "albumartist" => Get(MetadataField.AlbumArtist) ?? "Unknown Artist",
                "artist" => Get(MetadataField.TrackArtist, track) ?? Get(MetadataField.AlbumArtist) ?? "Unknown Artist",
                "title" when track is int n => Get(MetadataField.TrackTitle, n) ?? $"Track {n:00}",
                "track" when track is int n => Number(n, pad),
                "totaltracks" => Number(total, pad),
                "disc" => Number(disc is { Length: 2 } && int.TryParse(disc[0], out var position) ? position : release?.MediumPosition ?? 1, pad),
                "totaldiscs" => Number(disc is { Length: 2 } && int.TryParse(disc[1], out var count) ? count : release?.MediumCount ?? 1, pad),
                "date" => date ?? "Unknown Date",
                "year" => year ?? "Unknown Year",
                "genre" => genre is null ? "Unknown Genre" : GenreNames.ForField(MetadataField.Genre, genre, japaneseGenres),
                "catalog" => Get(MetadataField.CatalogNumber) ?? "Unknown Catalog",
                "barcode" => Get(MetadataField.Barcode) ?? "Unknown Barcode",
                "format" => format == AudioFormat.LameMp3 ? "MP3" : format.ToString().ToUpperInvariant(),
                _ => throw InvalidTemplate()
            };
            // "Song A / Song B" becomes "Song A_Song B": the spaces only belong to the separator in titles and tags.
            // Only values are changed, so spaces written in the template itself stay.
            return SpacedSlash().Replace(value, "$1");
        });
        var safe = ReplaceInvalidCharacters(expanded, useFullWidthCharacters).Trim().TrimEnd('.', ' ');
        if (safe.Length > 110)
            safe = safe[..(char.IsHighSurrogate(safe[109]) ? 109 : 110)].TrimEnd('.', ' ');
        if (safe.Length == 0) throw InvalidTemplate();
        return FfmpegAlbumExporter.ValidStem(safe) ? safe : "_" + safe;
    }

    internal static string ReplaceInvalidCharacters(string name, bool useFullWidthCharacters)
    {
        var result = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            var replacement = useFullWidthCharacters ? c switch
            {
                '/' => "／", ':' => "，", '?' => "？", '*' => "＊", '\\' => "＼",
                '"' => "” ", '<' => "＜", '>' => "＞", '|' => "｜", _ => null
            } : null;
            if (replacement is not null) result.Append(replacement);
            else result.Append(FfmpegAlbumExporter.InvalidCharacter(c) ? '_' : c);
        }
        return result.ToString();
    }

    private static AlbumExportException InvalidTemplate() => new(ExportError.InvalidTemplate);
    private static AlbumExportException InvalidFolder() => new(ExportError.InvalidFolder);

    [GeneratedRegex(@"\{([A-Za-z]+)(?::(0{1,4}))?\}", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();

    [GeneratedRegex(@"\s+([/／])\s+", RegexOptions.CultureInvariant)]
    private static partial Regex SpacedSlash();
}
