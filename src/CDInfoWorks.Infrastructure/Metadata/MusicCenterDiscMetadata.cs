using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Infrastructure.Metadata;

public sealed record MusicCenterImport(MetadataCandidate Candidate, IReadOnlyList<AudioTagFileReference> Files);

public static class MusicCenterDiscMetadata
{
    public static MetadataCandidate Read(string folder, DiscToc toc, CancellationToken token) => ReadWithFiles(folder, toc, token).Candidate;

    public static MusicCenterImport ReadWithFiles(string folder, DiscToc toc, CancellationToken token)
    {
        var sources = MusicCenterTagTransfer.ReadSourceFolder(new AudioTagEditor(), folder, token);
        var identity = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var candidate = Create(toc, sources, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToUpperInvariant()))));
        return new(candidate, sources.OrderBy(MusicCenterTagTransfer.TrackNumber).Select(file => new AudioTagFileReference(file.Path, file.Version)).ToArray());
    }

    public static MetadataCandidate Create(DiscToc toc, IReadOnlyList<AudioFileTags> sources, string identity)
    {
        if (sources.Count == 0) throw new TagTransferException(TagTransferFailure.NoSourceFiles);
        if (sources.Count != toc.Tracks.Length || toc.Tracks.Any(track => track.Kind != TrackKind.Audio))
            throw new TagTransferException(TagTransferFailure.TrackCount);
        var numbers = sources.Select(MusicCenterTagTransfer.TrackNumber).ToArray();
        if (numbers.Any(number => number is null) || numbers.Distinct().Count() != sources.Count)
            throw new TagTransferException(TagTransferFailure.InvalidNumbering);
        var byNumber = sources.ToDictionary(file => MusicCenterTagTransfer.TrackNumber(file)!.Value);
        var ordered = new List<AudioFileTags>(sources.Count);
        var discs = sources.Select(file => MusicCenterTagTransfer.Number(file, AudioTagField.Disc)).OfType<int>().Distinct().ToArray();
        var totals = sources.Select(file => MusicCenterTagTransfer.Number(file, AudioTagField.DiscTotal)).OfType<int>().Distinct().ToArray();
        if (discs.Length > 1 || totals.Length > 1) throw new TagTransferException(TagTransferFailure.AmbiguousTrack);
        for (var i = 0; i < toc.Tracks.Length; i++)
        {
            var number = toc.Tracks[i].Number;
            if (!byNumber.TryGetValue(number, out var file) ||
                !MusicCenterTagTransfer.SameDuration(file, TimeSpan.FromMilliseconds(toc.TrackDurationMilliseconds(i))))
                throw new TagTransferException(TagTransferFailure.UnmatchedTrack, number);
            ordered.Add(file);
        }

        var fields = ImmutableDictionary.CreateBuilder<FieldKey, string>();
        void Add(MetadataField field, string? value, int? number = null)
        {
            if (!string.IsNullOrWhiteSpace(value)) fields.Add(new(field, number), value);
        }
        string? Common(AudioTagField field) => Consensus(ordered.Select(file => Value(file, field)));
        string? Custom(params string[] names) => Consensus(ordered.Select(file => file.Fields
            .FirstOrDefault(field => field.Field is null && names.Contains(MusicCenterTagTransfer.NormalizeName(field.Name)))?.Values.FirstOrDefault()));
        var title = Common(AudioTagField.Album);
        var artist = Common(AudioTagField.AlbumArtist);
        var artistSort = Common(AudioTagField.AlbumArtistSort);
        var date = Common(AudioTagField.Date);
        var label = Custom("LABEL", "PUBLISHER");
        var barcode = Custom("BARCODE");
        var catalog = Custom("CATALOGNUMBER");
        Add(MetadataField.AlbumTitle, title);
        Add(MetadataField.AlbumArtist, artist);
        Add(MetadataField.ReleaseDate, date);
        Add(MetadataField.Genre, Common(AudioTagField.Genre));
        Add(MetadataField.Label, label);
        Add(MetadataField.Barcode, barcode);
        Add(MetadataField.CatalogNumber, catalog);
        Add(MetadataField.AlbumSort, Common(AudioTagField.AlbumSort));
        Add(MetadataField.AlbumArtistSort, artistSort);
        if (discs is [var disc] && totals is [var total] && disc <= total)
            Add(MetadataField.DiscNumber, FormattableString.Invariant($"{disc}/{total}"));

        var tracks = ordered.Select(file =>
        {
            var number = MusicCenterTagTransfer.TrackNumber(file)!.Value;
            var trackTitle = Value(file, AudioTagField.Title);
            var trackArtist = Value(file, AudioTagField.Artist);
            var sort = Value(file, AudioTagField.ArtistSort);
            var genre = Value(file, AudioTagField.Genre);
            var isrc = Value(file, AudioTagField.Isrc);
            var credits = ImmutableArray.CreateBuilder<TrackCredit>();
            void Credit(MetadataField field, AudioTagField tag, string role)
            {
                if (Value(file, tag) is not { } value) return;
                Add(field, value, number);
                credits.Add(new(role, value, null, null, null, []));
            }
            Credit(MetadataField.Lyricist, AudioTagField.Lyricist, "lyricist");
            Credit(MetadataField.Composer, AudioTagField.Composer, "composer");
            Credit(MetadataField.Arranger, AudioTagField.Arranger, "arranger");
            Add(MetadataField.TitleSort, Value(file, AudioTagField.TitleSort), number);
            Add(MetadataField.ArtistSort, sort, number);
            Add(MetadataField.ComposerSort, Value(file, AudioTagField.ComposerSort), number);
            return new ReleaseTrack(number, number.ToString(CultureInfo.InvariantCulture), trackTitle, null,
                (int)file.Duration!.Value.TotalMilliseconds, Artist(trackArtist, sort), credits.ToImmutable())
                { Genre = genre, Isrc = isrc };
        }).ToImmutableArray();
        var covers = ordered.Select(file => file.Cover).OfType<AudioTagImage>()
            .Where(cover => MusicCenterTagTransfer.IsSupportedCover(cover.Data)).ToArray();
        return MetadataComparison.WithComparableFields(new(Guid.NewGuid(), new(MetadataProviderIds.MusicCenter, identity, null, DateTimeOffset.UtcNow),
            fields.ToImmutable())
        {
            MatchKind = MetadataMatchKind.FuzzyToc,
            Release = new(identity, null, title ?? "", Artist(artist, artistSort), date, null, barcode, [new(label, catalog)],
                null, null, discs.FirstOrDefault(), totals.FirstOrDefault(), null, "CD", tracks.Length, tracks),
            EmbeddedCover = covers.Length > 0 && covers.All(cover => cover.Data.AsSpan().SequenceEqual(covers[0].Data)) ? covers[0] : null
        });
    }

    private static string? Value(AudioFileTags file, AudioTagField field) =>
        MetadataComparison.JoinNames(file.Fields.FirstOrDefault(value => value.Field == field)?.Values ?? [])
            is { Length: > 0 } text ? text : null;

    private static string? Consensus(IEnumerable<string?> values) =>
        values.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal).Take(2).ToArray()
            is [var value] ? value : null;

    private static ImmutableArray<ArtistCredit> Artist(string? name, string? sort) =>
        name is null ? [] : [new(null, name, sort, "")];
}
