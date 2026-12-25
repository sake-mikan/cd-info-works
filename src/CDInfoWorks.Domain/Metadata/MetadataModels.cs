using System.Collections.Immutable;

namespace CDInfoWorks.Domain.Metadata;

public static class MetadataProviderIds
{
    public const string MusicBrainz = "musicbrainz";
    public const string FreedbJapanese = "freedb-ja";
    public const string CdInfoMaster = "cd-info-master";
    public const string MusicCenter = "music-center";
}
public enum MetadataField
{
    AlbumTitle, AlbumArtist, ReleaseDate, Genre, CatalogNumber, Barcode, TrackTitle, TrackArtist, Isrc,
    ReleaseYear, ReleaseCountry, Label, MediaFormat, DiscNumber, Lyricist, Composer, Arranger, TrackGenre, TrackLength,
    AlbumSort, AlbumArtistSort, TitleSort, ArtistSort, ComposerSort
}
public readonly record struct FieldKey(MetadataField Field, int? TrackNumber = null);
public sealed record MetadataSource(string ProviderId, string RecordId, Uri? SourceUri, DateTimeOffset RetrievedAt);
public sealed record MetadataCandidate(Guid Id, MetadataSource Source, ImmutableDictionary<FieldKey, string> Fields)
{
    public MetadataMatchKind MatchKind { get; init; } = MetadataMatchKind.Unspecified;
    public ReleaseMetadata? Release { get; init; }
    public AudioTagImage? EmbeddedCover { get; init; }
}
public enum ValueOrigin { Provider, User }
// A selected field retains its exact source candidate. User edits are explicitly marked.
public sealed record FieldSelection(string Value, ValueOrigin Origin, Guid? CandidateId);
public sealed record MetadataDraft(ImmutableArray<MetadataCandidate> Candidates, ImmutableDictionary<FieldKey, FieldSelection> Selections);

// Construction is possible only after validating an explicit confirmation.
public sealed class ConfirmedMetadata
{
    public Guid ConfirmationId { get; }
    public DateTimeOffset ConfirmedAt { get; }
    public ImmutableArray<MetadataCandidate> Candidates { get; }
    public ImmutableDictionary<FieldKey, FieldSelection> Fields { get; }

    private ConfirmedMetadata(MetadataDraft draft, DateTimeOffset confirmedAt)
    {
        ConfirmationId = Guid.NewGuid();
        ConfirmedAt = confirmedAt;
        Candidates = draft.Candidates;
        Fields = draft.Selections;
    }

    private ConfirmedMetadata(ConfirmedMetadata source, ImmutableDictionary<FieldKey, FieldSelection> fields)
    {
        ConfirmationId = source.ConfirmationId;
        ConfirmedAt = source.ConfirmedAt;
        Candidates = source.Candidates;
        Fields = fields;
    }

    /// <summary>
    /// The confirmed values as they are written to files. Each value was checked against its source first, so the
    /// spelling can follow the user's settings here. Values the user typed are never changed.
    /// </summary>
    public ConfirmedMetadata WithSavedSpelling(Func<FieldKey, string, string> spell) =>
        new(this, SavedSpelling(Fields, spell));

    public static ImmutableDictionary<FieldKey, FieldSelection> SavedSpelling(
        ImmutableDictionary<FieldKey, FieldSelection> fields, Func<FieldKey, string, string> spell) =>
        fields.SetItems(fields.Where(pair => pair.Value.Origin == ValueOrigin.Provider)
            .Select(pair => KeyValuePair.Create(pair.Key, pair.Value with { Value = spell(pair.Key, pair.Value.Value) })));

    public static ConfirmedMetadata Confirm(MetadataDraft draft, bool userConfirmed, DateTimeOffset confirmedAt)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (!userConfirmed)
            throw new InvalidOperationException("Explicit user confirmation is required.");
        if (draft.Candidates.IsDefault || draft.Selections is null || draft.Selections.Count == 0)
            throw new ArgumentException("A nonempty draft is required.", nameof(draft));
        if (draft.Candidates.Any(c => c is null || c.Id == Guid.Empty || c.Source is null ||
                string.IsNullOrWhiteSpace(c.Source.ProviderId) || string.IsNullOrWhiteSpace(c.Source.RecordId) ||
                c.Fields is null))
            throw new ArgumentException("Candidates must have an identifier, source and fields.", nameof(draft));
        if (draft.Candidates.Select(c => c.Id).Distinct().Count() != draft.Candidates.Length)
            throw new ArgumentException("Candidate identifiers must be unique.", nameof(draft));

        foreach (var (key, selection) in draft.Selections)
        {
            var trackField = key.Field is MetadataField.TrackTitle or MetadataField.TrackArtist or MetadataField.Isrc
                or MetadataField.Lyricist or MetadataField.Composer or MetadataField.Arranger or MetadataField.TrackGenre or MetadataField.TrackLength
                or MetadataField.TitleSort or MetadataField.ArtistSort or MetadataField.ComposerSort;
            if (!Enum.IsDefined(key.Field) ||
                (trackField ? key.TrackNumber is null or < 1 or > 99 : key.TrackNumber is not null))
                throw new ArgumentException("Invalid metadata field scope.", nameof(draft));
            if (selection is null || string.IsNullOrWhiteSpace(selection.Value))
                throw new ArgumentException("Selected values must not be empty.", nameof(draft));
            if (selection.Origin == ValueOrigin.User)
            {
                if (selection.CandidateId is not null)
                    throw new ArgumentException("User edits cannot claim a provider value.", nameof(draft));
                continue;
            }
            if (selection.Origin != ValueOrigin.Provider || selection.CandidateId is null)
                throw new ArgumentException("Invalid value provenance.", nameof(draft));
            var candidate = draft.Candidates.SingleOrDefault(c => c.Id == selection.CandidateId);
            if (candidate is null || !candidate.Fields.TryGetValue(key, out var value) || value != selection.Value)
                throw new ArgumentException("The selected value must match its source.", nameof(draft));
        }
        return new ConfirmedMetadata(draft, confirmedAt);
    }
}
