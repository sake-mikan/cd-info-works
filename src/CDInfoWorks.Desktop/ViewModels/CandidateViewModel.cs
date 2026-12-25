using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CDInfoWorks.Desktop.Localization;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Desktop.ViewModels;

public sealed partial class CandidateViewModel(MetadataCandidate candidate) : ObservableObject
{
    public MetadataCandidate Candidate { get; } = candidate;
    internal MetadataCandidate Comparable { get; } = MetadataComparison.WithComparableFields(candidate);
    [ObservableProperty] private bool isChecked;
    public SourceBadge Source => SourceBadge.For(Candidate.Source.ProviderId);
    public string MatchBadge => UiStrings.Get(MatchLabelKey, editionCulture);
    private string MatchLabelKey => Candidate.MatchKind switch
    {
        MetadataMatchKind.ExactDiscId => "ExactMatch",
        MetadataMatchKind.FuzzyToc when Candidate.Source.ProviderId is MetadataProviderIds.CdInfoMaster or MetadataProviderIds.MusicCenter => "TrackLengthsMatch",
        MetadataMatchKind.FuzzyToc => "FuzzyMatch",
        MetadataMatchKind.ExactProductIdentifier => "ProductIdentifierMatch",
        _ => "OtherMatch"
    };
    public string TocBadge { get; private set; } = "";
    public string Coverage { get; private set; } = "";
    public string EditionIdentity => Candidate.Release is { } release
        ? string.Join(" · ", new[] { release.Date, release.Country, string.Join(" / ", release.Labels.Select(label => label.CatalogNumber)) }
            .Where(value => !string.IsNullOrWhiteSpace(value))) : "";
    public string EditionMedia => Candidate.Release is { } release
        ? string.Join(" · ", new[] { release.Barcode, $"{release.Format} {release.MediumPosition}/{release.MediumCount}",
            DisplayEditionNote(release.Disambiguation, editionCulture) }.Where(value => !string.IsNullOrWhiteSpace(value))) : "";
    public IBrush MatchBrush => Brush.Parse(Candidate.MatchKind switch
    {
        MetadataMatchKind.ExactDiscId => "#226047",
        MetadataMatchKind.FuzzyToc => "#85500E",
        _ => "#485D72"
    });
    internal int MatchRank => Candidate.MatchKind switch
    {
        MetadataMatchKind.ExactDiscId => 0, MetadataMatchKind.ExactProductIdentifier => 1,
        MetadataMatchKind.FuzzyToc => 2, _ => 3
    };
    internal int TocRank { get; private set; }
    internal double CoverageRatio { get; private set; }
    public string SourceTooltip => UiStrings.Get(Source.Name switch
    {
        "Player" => "SourcePlayerTip", "MusicBrainz" => "SourceMusicBrainzTip",
        "CD Info Master" => "SourceCdInfoMasterTip", "Music Center for PC" => "SourceMusicCenterTip", _ => "SourceFreedbTip"
    }, editionCulture);
    public bool HasTocMismatch { get; private set; }
    private CultureInfo editionCulture = CultureInfo.CurrentUICulture;
    internal (string Provider, string Record) Key => (Candidate.Source.ProviderId, RecordKey(Candidate));
    internal static string RecordKey(MetadataCandidate candidate) => candidate.Release is { MediumCount: > 1, MediumPosition: > 0 } release
        ? FormattableString.Invariant($"{candidate.Source.RecordId}/{release.MediumPosition}") : candidate.Source.RecordId;
    public string Title => Candidate.Release?.Title ?? Candidate.Fields.GetValueOrDefault(new(MetadataField.AlbumTitle), "—");
    public string Artist => JoinArtists(Candidate.Release?.Artists ?? []);
    public string Edition => Candidate.Release is { } r ?
        string.Join(" | ", new[] { r.Date, r.Country, string.Join(" / ", r.Labels.Select(l => l.CatalogNumber)),
            r.Barcode, $"{r.Format} {r.MediumPosition}/{r.MediumCount}", DisplayEditionNote(r.Disambiguation, editionCulture) }
            .Where(s => !string.IsNullOrWhiteSpace(s))) : Candidate.Source.ProviderId;

    private string? DisplayEditionNote(string? note, CultureInfo culture) =>
        Candidate.Source.ProviderId == MetadataProviderIds.FreedbJapanese && note is not null && culture.TwoLetterISOLanguageName == "ja"
            ? GenreNames.ToJapanese(note) : note;

    internal void SetEvidence(DiscToc? toc, CultureInfo culture)
    {
        editionCulture = culture;
        string T(string key) => UiStrings.Get(key, culture);
        var count = Candidate.Release?.TrackCount;
        HasTocMismatch = toc is not null && count is int known && known != toc.Tracks.Length;
        var lengths = 0;
        if (toc is not null)
            for (var i = 0; i < toc.Tracks.Length; i++)
            {
                var track = toc.Tracks[i];
                if (!long.TryParse(Comparable.Fields.GetValueOrDefault(new(MetadataField.TrackLength, track.Number)),
                    NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds) || milliseconds > 6_000_000) continue;
                lengths++;
                if (Math.Abs(milliseconds - toc.TrackDurationMilliseconds(i)) > 2000) HasTocMismatch = true;
            }
        var total = toc?.Tracks.Length ?? 0;
        TocRank = HasTocMismatch ? 3 : lengths == total && count == total ? 0 : lengths > 0 || count is not null ? 1 : 2;
        TocBadge = HasTocMismatch ? T("TocDifferentBadge") : total == 0 || (count is null && lengths == 0) ? T("TocUnknownBadge") :
            lengths == total && count == total ? T("TocCompatibleBadge") : UiStrings.Format("TocPartialBadge", culture, lengths, total);
        var coverage = Comparable.Fields.Keys.Count(key => key.Field is
            MetadataField.Lyricist or MetadataField.Composer or MetadataField.Arranger or MetadataField.TrackGenre or MetadataField.Genre);
        CoverageRatio = count is > 0 || total > 0 ? Math.Min(1d, (double)coverage / (1 + 4 * (count ?? total))) : 0d;
        Coverage = count is > 0 || total > 0
            ? UiStrings.Format("CoverageTotal", culture, coverage, 1 + 4 * (count ?? total))
            : UiStrings.Format("MetadataCoverage", culture, coverage);
        OnPropertyChanged(nameof(MatchBadge));
        OnPropertyChanged(nameof(TocBadge));
        OnPropertyChanged(nameof(HasTocMismatch));
        OnPropertyChanged(nameof(Coverage));
        OnPropertyChanged(nameof(Edition));
        OnPropertyChanged(nameof(EditionMedia));
        OnPropertyChanged(nameof(SourceTooltip));
    }
    public string Describe(CultureInfo culture)
    {
        string T(string key) => UiStrings.Get(key, culture);
        string Value(string? value) => string.IsNullOrEmpty(value) ? "—" : value;
        var r = Candidate.Release;
        if (r is null) return Title;
        var summary = string.Join("\n", new[]
        {
            Title, Artist,
            $"{T(Candidate.Source.ProviderId == MetadataProviderIds.MusicBrainz ? "ReleaseLabel" : "RecordLabel")}: {r.ReleaseId}",
            $"Release Group: {Value(r.ReleaseGroupId)}",
            $"{T("DateCountryLabel")}: {Value(r.Date)} / {Value(r.Country)}",
            $"{T("LabelsLabel")}: {Value(string.Join(" / ", r.Labels.Select(l => $"{Value(l.Name)} [{Value(l.CatalogNumber)}]")))}",
            $"{T("BarcodeLabel")}: {Value(r.Barcode)}",
            $"{T("MediaLabel")}: {Value(r.Format)} {r.MediumPosition}/{r.MediumCount} {Value(r.MediumTitle)}",
            $"{T("EditionLabel")}: {Value(DisplayEditionNote(r.Disambiguation, culture))} / {Value(r.Status)}",
            $"{T("SortLabel")}: {Value(string.Join(" / ", r.Artists.Select(a => a.SortName).Where(s => s is not null)))}",
            $"{T("SourceLabel")}: {Candidate.Source.ProviderId} / {Candidate.Source.SourceUri}",
            $"{T("RetrievedLabel")}: {Candidate.Source.RetrievedAt.ToString("u", culture)}",
            $"{T("MatchLabel")}: {T(MatchLabelKey)}",
            $"{T("TrackCountLabel")}: {r.TrackCount?.ToString(culture) ?? "—"} / {r.Tracks.Length}"
        });
        var trackDetails = r.Tracks.Select(track =>
            $"{track.Position:00}  {track.Title}\n" + string.Join("\n",
                new[] { track.RecordingId is { } id ? $"Recording MBID: {id}" : "" }
                    .Concat(track.Credits.Select(credit => $"{credit.Role}: {credit.Name}" +
                        (credit.Attributes.IsEmpty ? "" : $" ({string.Join(", ", credit.Attributes)})")))
                    .Where(line => line.Length > 0)));
        return string.Join("\n\n", new[] { summary }.Concat(trackDetails));
    }
    internal static string JoinArtists(IEnumerable<ArtistCredit> artists) => string.Concat(artists.Select(a => a.Name + a.JoinPhrase));
}

public sealed record SourceBadge(string Name, IBrush Color)
{
    /// <summary>Theme resource for this source's name or mark when it is drawn as text.</summary>
    public string TextResource { get; init; } = "StudioSecondary";

    private static readonly SourceBadge Player = new("Player", Brush.Parse("#126D5D")) { TextResource = "StudioPlayerText" };
    private static readonly SourceBadge MusicBrainz = new("MusicBrainz", Brush.Parse("#3C54A2")) { TextResource = "StudioMusicBrainzText" };
    private static readonly SourceBadge Freedb = new("freedb 日本語", Brush.Parse("#774783")) { TextResource = "StudioFreedbText" };
    private static readonly SourceBadge Master = new("CD Info Master", Brush.Parse("#805419")) { TextResource = "StudioMasterText" };
    private static readonly SourceBadge MusicCenter = new("Music Center for PC", Brush.Parse("#4D5A2B")) { TextResource = "StudioMusicCenterText" };
    private static readonly SourceBadge Other = new("?", Brush.Parse("#59697E"));
    internal static SourceBadge For(string provider) => provider switch
    {
        "player-discdata" or "cdplayer-ini" => Player,
        MetadataProviderIds.MusicBrainz => MusicBrainz,
        MetadataProviderIds.FreedbJapanese => Freedb,
        MetadataProviderIds.CdInfoMaster => Master,
        MetadataProviderIds.MusicCenter => MusicCenter,
        _ => Other
    };
}

public sealed partial class TrackViewModel(int number, MetadataCellViewModel title, MetadataCellViewModel artist,
    MetadataCellViewModel lyricist, MetadataCellViewModel composer, MetadataCellViewModel arranger,
    MetadataCellViewModel genre, MetadataCellViewModel duration) : ObservableObject
{
    public int Number => number;
    public MetadataCellViewModel Title { get; } = title;
    public MetadataCellViewModel Artist { get; } = artist;
    public MetadataCellViewModel Lyricist { get; } = lyricist;
    public MetadataCellViewModel Composer { get; } = composer;
    public MetadataCellViewModel Arranger { get; } = arranger;
    public MetadataCellViewModel Genre { get; } = genre;
    public MetadataCellViewModel Duration { get; } = duration;
    public bool HasDifferences => Title.HasConflict || Artist.HasConflict || Lyricist.HasConflict ||
        Composer.HasConflict || Arranger.HasConflict || Genre.HasConflict || Duration.HasConflict;
    [ObservableProperty] private bool isComplete;
}
