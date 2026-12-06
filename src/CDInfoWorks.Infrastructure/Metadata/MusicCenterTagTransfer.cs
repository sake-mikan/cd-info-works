using System.Globalization;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Infrastructure.Metadata;

public sealed record TagTransferTarget(AudioFileTags File, int Track);
public sealed record TagTransferItem(string SourcePath, string TargetPath, int Track, AudioTagChange Change);

public enum TagTransferFailure { InvalidNumbering, AmbiguousTrack, UnmatchedTrack, SameFile, NoSourceFiles, TrackCount }

public sealed class TagTransferException(TagTransferFailure failure, int? track = null) : IOException(failure.ToString())
{
    public TagTransferFailure Failure { get; } = failure;
    public int? Track { get; } = track;
}

public static class MusicCenterTagTransfer
{
    private static readonly TimeSpan MaximumDurationDifference = TimeSpan.FromSeconds(1);
    private static readonly HashSet<string> DescriptiveFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "LABEL", "PUBLISHER", "CATALOGNUMBER", "CATALOG_NUMBER", "BARCODE"
    };

    public static IReadOnlyList<TagTransferItem> Plan(IReadOnlyList<AudioFileTags> sources, IReadOnlyList<TagTransferTarget> targets,
        bool japaneseGenres)
    {
        if (sources.Count == 0) throw new TagTransferException(TagTransferFailure.NoSourceFiles);
        var byTrack = sources.Where(file => TrackNumber(file) is not null).ToLookup(file => TrackNumber(file)!.Value);
        var usedSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedTargets = new HashSet<(int? Disc, int Track)>();
        var sourcePaths = sources.Select(source => source.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plan = new List<TagTransferItem>(targets.Count);
        int? pairedDiscWithoutTargetDisc = null;
        foreach (var (target, track) in targets)
        {
            if (sourcePaths.Contains(target.Path)) throw new TagTransferException(TagTransferFailure.SameFile, track);
            var disc = Number(target, AudioTagField.Disc);
            if (track is < 1 or > 99 || !usedTargets.Add((disc, track)))
                throw new TagTransferException(TagTransferFailure.InvalidNumbering, track);
            var matches = byTrack[track].Where(source => CompatibleDisc(source, disc) && SameDuration(source, target)).Take(2).ToArray();
            if (matches.Length == 0) throw new TagTransferException(TagTransferFailure.UnmatchedTrack, track);
            if (matches.Length > 1 || !usedSources.Add(matches[0].Path))
                throw new TagTransferException(TagTransferFailure.AmbiguousTrack, track);
            var source = matches[0];
            if (disc is null && Number(source, AudioTagField.Disc) is int sourceDisc)
            {
                if (pairedDiscWithoutTargetDisc is int previousDisc && sourceDisc != previousDisc)
                    throw new TagTransferException(TagTransferFailure.AmbiguousTrack, track);
                pairedDiscWithoutTargetDisc = sourceDisc;
            }
            plan.Add(new(source.Path, target.Path, track, Changes(source, target, japaneseGenres)));
        }
        return plan;
    }

    public static int? TrackNumber(AudioFileTags file) => Number(file, AudioTagField.Track);

    internal static int? Number(AudioFileTags file, AudioTagField field) =>
        int.TryParse(file.Fields.FirstOrDefault(value => value.Field == field)?.Values.FirstOrDefault(),
            NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : null;

    private static bool CompatibleDisc(AudioFileTags source, int? targetDisc)
    {
        var sourceDisc = Number(source, AudioTagField.Disc);
        return targetDisc is null || sourceDisc is null || sourceDisc == targetDisc;
    }

    private static bool SameDuration(AudioFileTags source, AudioFileTags target) =>
        SameDuration(source, target.Duration);

    internal static bool SameDuration(AudioFileTags source, TimeSpan? duration) =>
        source.Duration is { Ticks: > 0 } sourceTime && duration is { Ticks: > 0 } targetTime &&
        (sourceTime - targetTime).Duration() <= MaximumDurationDifference;

    public static IReadOnlyList<AudioFileTags> ReadSourceFolder(AudioTagEditor editor, string directory, CancellationToken token)
    {
        var sources = new List<AudioFileTags>();
        foreach (var path in Directory.EnumerateFiles(directory).Where(AudioTagEditor.Supports))
        {
            token.ThrowIfCancellationRequested();
            try { sources.Add(editor.Read(path, includeDuration: true)); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or TagLib.UnsupportedFormatException or TagLib.CorruptFileException)
            { /* Files that cannot be read cannot be paired. */ }
        }
        return sources;
    }

    private static AudioTagChange Changes(AudioFileTags source, AudioFileTags target, bool japaneseGenres)
    {
        var fields = new List<AudioTagFieldValue>();
        foreach (var field in source.Fields)
        {
            if (field.Values.Count == 0 || field.Field is AudioTagField.Track or AudioTagField.TrackTotal or AudioTagField.Disc or AudioTagField.DiscTotal ||
                (field.Field is null && !DescriptiveFields.Contains(field.Name))) continue;
            var previous = target.Fields.FirstOrDefault(value => value.Field == field.Field &&
                (field.Field is not null || NormalizeName(value.Name) == NormalizeName(field.Name)));
            IReadOnlyList<string> values = field.Field == AudioTagField.Genre && japaneseGenres
                ? field.Values.Select(GenreNames.ToJapanese).Where(value => value.Length > 0).ToArray() : field.Values;
            if (values.Count != 0 && !(previous?.Values ?? []).SequenceEqual(values))
                fields.Add(field with { Name = previous?.Name ?? field.Name, Values = values });
        }
        var cover = source.Cover is { } image && IsSupportedCover(image.Data) &&
            (target.Cover is null || !target.Cover.Data.AsSpan().SequenceEqual(image.Data)) ? image : null;
        return new(fields.DistinctBy(field => field.Field is { } key ? ":" + key : NormalizeName(field.Name)).ToArray(), cover is not null, cover);
    }

    internal static string NormalizeName(string name) =>
        name.Replace("_", "", StringComparison.Ordinal).ToUpperInvariant();

    internal static bool IsSupportedCover(byte[] bytes)
    {
        try { FrontCover.FromBytes(bytes); return true; }
        catch (InvalidDataException) { return false; }
    }
}
