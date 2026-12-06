using System.Collections.Immutable;

namespace CDInfoWorks.Domain.Metadata;

public enum MetadataMatchKind { Unspecified, ExactDiscId, FuzzyToc, ExactProductIdentifier }
public sealed record ArtistCredit(string? Id, string Name, string? SortName, string JoinPhrase);
public sealed record LabelMetadata(string? Name, string? CatalogNumber);
public sealed record TrackCredit(string Role, string Name, string? ArtistId, string? WorkId,
    string? Direction, ImmutableArray<string> Attributes);
public sealed record ReleaseTrack(int Position, string? Number, string? Title, string? RecordingId,
    int? LengthMilliseconds, ImmutableArray<ArtistCredit> Artists, ImmutableArray<TrackCredit> Credits)
{
    public string? Genre { get; init; }
    public string? Isrc { get; init; }
}
public sealed record ReleaseMetadata(string ReleaseId, string? ReleaseGroupId, string Title,
    ImmutableArray<ArtistCredit> Artists, string? Date, string? Country, string? Barcode,
    ImmutableArray<LabelMetadata> Labels, string? Disambiguation, string? Status,
    int MediumPosition, int MediumCount, string? MediumTitle, string? Format, int? TrackCount,
    ImmutableArray<ReleaseTrack> Tracks);
