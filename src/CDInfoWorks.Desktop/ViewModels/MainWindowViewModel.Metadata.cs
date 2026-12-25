using System.Collections.Immutable;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CDInfoWorks.Desktop.Settings;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Metadata;

namespace CDInfoWorks.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal Func<DiscToc, CancellationToken, Task<MetadataCandidate?>>? ReadSavedPlayerMetadata { get; set; }

    internal MainWindowViewModel ReviewSavedDisc(DiscToc disc)
    {
        var review = new MainWindowViewModel(null, providerFactory!, DiscIdentifiers.MusicBrainz,
            freedbProvider: freedbProvider, cdInfoMasterProvider: cdInfoMasterProvider)
        {
            toc = disc, DiscId = DiscIdentifiers.MusicBrainz(disc), ChoicesStore = ChoicesStore, SuggestMetadata = SuggestMetadata,
            SourcePriority = SourcePriority, CreditPriority = CreditPriority, GenrePriority = GenrePriority, SuggestionOrder = SuggestionOrder,
            IgnoreVoiceCredit = IgnoreVoiceCredit, VoiceCreditSaving = VoiceCreditSaving,
            ReadSavedPlayerMetadata = ReadSavedPlayerMetadata, AutoLookupCdInfoMaster = AutoLookupCdInfoMaster
        };
        review.SetLanguage(Language);
        review.RestoreMetadataChoices();
        review.RebuildMetadata();
        return review;
    }

    internal Task SearchSavedDiscAsync() => RunAsync("AutoLookupRunning", async token =>
    {
        var disc = toc!;
        var localMetadata = ReadPlayerAsync();
        await Task.WhenAll(SearchAfterTocAsync(disc, token, explicitLookup: true, localMetadata: localMetadata), localMetadata);

        async Task ReadPlayerAsync()
        {
            if (ReadSavedPlayerMetadata is null) return;
            try
            {
                if (await ReadSavedPlayerMetadata(disc, token) is { } player)
                {
                    token.ThrowIfCancellationRequested();
                    ReplaceProviderCandidates(player.Source.ProviderId, [player]);
                }
                SetPlayerLookup(Candidates.Any(row => row.Source.Name == "Player") ? "AutoLookupResults" : "PlayerNoRecord");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            { SetPlayerLookup("AutoLookupFailed"); }
        }
    });

    internal bool HasTagSelections => CurrentSelections().Count > 0;
    internal bool CanApplyReview => IsIdle && HasTagSelections && !HasMetadataConflicts &&
        comparedCandidates.All(candidate => candidate.Release?.TrackCount is not int count || count == Tracks.Count);
    internal IReadOnlyDictionary<int, IReadOnlyDictionary<string, string>> ReviewedTags()
    {
        var selections = CurrentSelections();
        return Tracks.ToDictionary(track => track.Number, track => CDInfoWorks.Infrastructure.Exporting.FfmpegAlbumExporter.BuildTags(
            selections, comparedCandidates, track.Number, Tracks.Count, JapaneseGenres));
    }
    private static readonly MetadataField[] AlbumKeys = [MetadataField.AlbumTitle, MetadataField.AlbumArtist, MetadataField.ReleaseYear,
        MetadataField.Genre, MetadataField.ReleaseDate, MetadataField.ReleaseCountry, MetadataField.Label, MetadataField.CatalogNumber,
        MetadataField.Barcode, MetadataField.MediaFormat, MetadataField.DiscNumber, MetadataField.AlbumSort, MetadataField.AlbumArtistSort];
    private readonly HashSet<CandidateViewModel> observedCandidates = [];
    private IReadOnlyList<MetadataCandidate> comparedCandidates = [];
    private Dictionary<FieldKey, MetadataCellViewModel> cells = [];
    private readonly Dictionary<FieldKey, SavedFieldChoice> fieldChoices = [];
    private readonly Dictionary<(string Provider, string Record), bool> candidateChecks = [];
    private MetadataCellViewModel? lastReview;
    internal DiscChoicesStore? ChoicesStore { get; set; }
    [ObservableProperty] private bool suggestMetadata;
    [ObservableProperty] private bool onlyDifferences;
    [ObservableProperty] private MetadataCellViewModel? reviewCell;
    internal int SourcePriority { get; set; }
    internal int CreditPriority { get; set; } = DesktopSettings.RecommendedFieldPriority;
    internal int GenrePriority { get; set; } = DesktopSettings.RecommendedFieldPriority;
    internal int SuggestionOrder { get; set; }
    internal bool IgnoreVoiceCredit { get; set; } = true;
    internal VoiceCreditSaving VoiceCreditSaving { get; set; } = VoiceCreditSaving.Remove;
    private IReadOnlyDictionary<string, bool> voiceActors = new Dictionary<string, bool>();
    internal static readonly int[][] SourceOrders = [[0, 1, 2], [1, 2, 0], [2, 0, 1], [0, 2, 1], [1, 0, 2], [2, 1, 0]];
    private bool syncingCandidates;
    private bool updatingCandidates;
    private bool confirmingMajority;
    private string? choicesState;
    public string ChoicesState => choicesState is { } state ? Text(state) : "";

    private void SetChoicesState(string? state)
    {
        if (choicesState == state) return;
        choicesState = state;
        OnPropertyChanged(nameof(ChoicesState));
    }

    internal void DeleteSavedChoices(string id)
    {
        ChoicesStore?.Delete(id);
        if (id == DiscId) SetChoicesState("SavedChoiceDirty");
    }

    public IReadOnlyList<MetadataCellViewModel> AlbumFields { get; private set; } = [];
    public IReadOnlyList<MetadataCellViewModel> AdditionalFields { get; private set; } = [];
    public IReadOnlyList<MetadataCellViewModel> AlbumDetailFields { get; private set; } = [];
    public IReadOnlyList<TrackViewModel> Tracks { get; private set; } = [];
    public IEnumerable<TrackViewModel> VisibleTracks => OnlyDifferences ? Tracks.Where(track => track.HasDifferences) : Tracks;
    public int PendingCount => ReviewCells(cell => cell.NeedsChoice).Count();
    public int RecommendedCount => ReviewCells(cell => cell.ReviewRecommended).Count();
    public string ReviewReasons => string.Join(" · ", ReviewCells(cell => cell.NeedsChoice || cell.ReviewRecommended)
        .Select(cell => (cell.NeedsChoice ? Text("ChoiceRequired") : Text("ReviewRecommended")) + " " +
            (cell.GroupedGenre ? Text("AllTrackGenres") : cell.Label)));
    public string AgreementLegend => Text("AgreementLegend");
    public string ChoiceRequiredLabel => Text("ChoiceRequired");
    public string ReviewRecommendedLabel => Text("ReviewRecommended");
    public bool ShowConfirmMajority => SuggestMetadata && SuggestionOrder == 0 && comparedCandidates.Count > 1;
    public string ConfirmMajorityLabel => Text("ConfirmMajority");
    public string ConfirmMajorityTip => Text("ConfirmMajorityTip");
    public bool ShowFillByListOrder => comparedCandidates.Count > 1;
    public string FillByListOrderLabel => Text("FillByListOrder");
    public string FillByListOrderTip => Text("FillByListOrderTip");
    public string ReviewMenuLabel => Text("ReviewMenu");
    public bool HasReviewItems => HasMetadataConflicts || RecommendedCount > 0;
    public string PreviewCandidateLabel => Text("PreviewCandidate");
    public IReadOnlyList<CandidateViewModel> VisibleCandidates => Candidates.OrderBy(row => row.Key.Provider != MetadataProviderIds.MusicCenter)
        .ThenBy(row => row.HasTocMismatch)
        .ThenBy(row => row.MatchRank).ThenBy(row => row.TocRank).ToArray();
    public string CompareSourcesLabel => Text("CompareSources");
    public string ManualSearchLabel => Text("ManualSearch");
    public string AdoptedLabel => Text("Adopted");
    public string ApplyCdTagsLabel => Text("ApplyCdTags");
    public string CloseReviewLabel => Text("TagClose");
    public IReadOnlyList<MetadataCellViewModel> ComparisonRows => cells.Values
        .Where(cell => cell.ShowCell && (cell.Options.Count > 0 || cell.IsManual)).ToArray();
    public bool HasComparisons => Candidates.Count > 0 || fieldChoices.Count > 0;
    public string DifferencesLabel => Text("DifferencesLabel");
    public string DifferencesHint => Text("DifferencesHint");
    public string NextReviewLabel => Text("NextReviewLabel");
    public string RememberChoicesLabel => Text("RememberChoicesLabel");
    public string NextFieldLabel => Text("NextFieldLabel");
    public string CandidateUseLabel => Text("CandidateUseLabel");
    public string AlbumSummary => string.Join("  ·  ", new[]
    {
        SelectedValue(MetadataField.Genre) is { } genre ? GenreNames.ForField(MetadataField.Genre, genre, JapaneseGenres) : null,
        SelectedValue(MetadataField.CatalogNumber) is { } catalog ? Text("FieldCatalogNumber") + " " + catalog : null
    }.Where(value => !string.IsNullOrWhiteSpace(value)));
    public bool CanRememberChoices => IsIdle && DiscId.Length > 0 && ChoicesStore is not null && (comparedCandidates.Count > 0 || fieldChoices.Count > 0);
    public string MetadataReviewSummary => comparedCandidates.Count == 0 ? CandidateUseLabel : FormatText(
        PendingCount > 0 ? "ReviewSummaryPending" : "ReviewSummary",
        comparedCandidates.Select(c => c.Source.ProviderId).Distinct().Count(), PendingCount, RecommendedCount,
        PendingCount - DetailsPendingCount, DetailsPendingCount);
    /// <summary>Shown while the checked candidates look like different CDs that share this disc's layout.</summary>
    public string DifferentDiscNotice => DiscMixCheck.Find(comparedCandidates) is { Count: > 1 } variants
        ? FormatText("DifferentDiscNotice", string.Join(" / ", variants.Select(variant => $"{variant.Value} [" + string.Join(", ",
            variant.Candidates.Select(candidate => ProviderName(candidate.Source.ProviderId)).Distinct()) + "]"))) : "";
    public string TrackLyricistColumn => Text("FieldLyricist");
    public string TrackComposerColumn => Text("FieldComposer");
    public string TrackArrangerColumn => Text("TrackArrangerColumn");
    public string TrackColumnFitLabel => Text("TrackColumnFit");
    public string TrackGenreColumn => Text("FieldTrackGenre");
    public string AlbumDetailsLabel => Text("AlbumDetailsLabel");
    public bool HasMetadataConflicts => cells.Values.Any(c => c.NeedsChoice);
    public int DetailsPendingCount => AlbumDetailFields.Count(cell => cell.NeedsChoice);
    public bool HasDetailsPending => DetailsPendingCount > 0;
    public string DetailsPendingBadge => FormatText("DetailsPendingBadge", DetailsPendingCount);
    public string DetailsPendingHint => Text("DetailsPendingHint");
    public string DetailsButtonDescription => HasDetailsPending ? $"{AlbumDetailsLabel} · {DetailsPendingBadge}" : AlbumDetailsLabel;
    public string ConflictNotice => Text("ConflictNotice");
    private MetadataCandidate? CoverSource => comparedCandidates.FirstOrDefault(candidate => candidate.EmbeddedCover is not null) ??
        MetadataComparison.UnambiguousMusicBrainzRelease(comparedCandidates);

    private void ObserveCandidates()
    {
        Candidates.CollectionChanged += CandidatesChanged;
        RebuildMetadata();
    }

    private void ChangeCandidateRows(Action change)
    {
        updatingCandidates = true;
        try { change(); }
        finally
        {
            updatingCandidates = false;
            RebuildMetadata();
        }
    }

    private void CandidatesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var row in observedCandidates.Where(row => !Candidates.Contains(row)).ToArray())
        {
            row.PropertyChanged -= CandidateChecked;
            observedCandidates.Remove(row);
        }
        foreach (var row in Candidates)
            if (observedCandidates.Add(row)) row.PropertyChanged += CandidateChecked;
        if (!updatingCandidates) RebuildMetadata();
    }

    private void CandidateChecked(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CandidateViewModel.IsChecked) || sender is not CandidateViewModel row) return;
        candidateChecks[row.Key] = row.IsChecked;
        if (DiscId.Length > 0) SetChoicesState("SavedChoiceDirty");
        if (!syncingCandidates) RebuildMetadata();
    }

    internal void ClearMetadataChoices()
    {
        fieldChoices.Clear();
        bulkChanges.Clear();
        candidateChecks.Clear();
        SelectedTrack = null;
        lastReview = null;
        ReviewCell = null;
        SetChoicesState(null);
    }

    internal void RestoreMetadataChoices()
    {
        if (ChoicesStore?.Load(DiscId) is not { } saved) return;
        foreach (var row in saved.Candidates ?? [])
            if (row is { Provider.Length: > 0, Record.Length: > 0 }) candidateChecks[(row.Provider, row.Record)] = row.Checked;
        foreach (var row in saved.Fields ?? [])
            if (row is { Value.Length: > 0 and <= 4096 }) fieldChoices[row.Field] = row;
        SetChoicesState("SavedChoiceRestored");
    }

    [RelayCommand]
    private void RememberChoices()
    {
        if (!CanRememberChoices) return;
        try
        {
            var checks = new Dictionary<(string Provider, string Record), bool>(candidateChecks);
            foreach (var row in Candidates) checks[row.Key] = row.IsChecked;
            ChoicesStore!.Save(DiscId, new([.. checks.Select(row => new SavedCandidateCheck(row.Key.Provider, row.Key.Record, row.Value))],
                [.. fieldChoices.Values], SelectedValue(MetadataField.AlbumTitle)));
            SetChoicesState("SavedChoiceState");
            SetStatus("ChoicesSaved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus("ChoicesSaveFailed"); }
    }

    private bool CanConfirmMajority() => IsIdle && ShowConfirmMajority && cells.Values.Any(cell => cell.ReviewRecommended);

    [RelayCommand(CanExecute = nameof(CanConfirmMajority))]
    private void ConfirmMajority()
    {
        if (!CanConfirmMajority()) return;
        if (ReviewCell?.ReviewRecommended == true) ReviewCell = lastReview = null;
        // Include every field in a grouped review item. Each field keeps its original source record.
        ChangeInBulk(() =>
        {
            foreach (var cell in cells.Values)
                if (cell.ReviewRecommended && cell.Recommendation is { } recommendation) cell.Choose(recommendation);
        });
        SetStatus("MajorityConfirmed");
    }

    /// <summary>The checked candidates, top of the candidate list first.</summary>
    private Guid[] CandidateListOrder() =>
        VisibleCandidates.Where(row => row.IsChecked).Select(row => row.Comparable.Id).ToArray();

    /// <summary>
    /// For a field nobody has decided yet, the value of the highest checked candidate in the candidate list that has one:
    /// what the top source leaves empty is taken from the next one down.
    /// </summary>
    internal static MetadataChoice? ListOrderChoice(MetadataCellViewModel cell, IReadOnlyList<Guid> order)
    {
        if (!cell.CanEdit || cell.IsManual || cell.Selected is not null || cell.Options.Count == 0) return null;
        foreach (var id in order)
            if (cell.SourceChoices.FirstOrDefault(choice => choice.CandidateId == id && choice.Value.Length > 0) is { } choice)
                return choice;
        return null;
    }

    private bool CanFillByListOrder()
    {
        if (!IsIdle || !ShowFillByListOrder) return false;
        var order = CandidateListOrder();
        return cells.Values.Any(cell => ListOrderChoice(cell, order) is not null);
    }

    [RelayCommand(CanExecute = nameof(CanFillByListOrder))]
    private void FillByListOrder()
    {
        if (!CanFillByListOrder()) return;
        var order = CandidateListOrder();
        if (ReviewCell is { } open && ListOrderChoice(open, order) is not null) ReviewCell = lastReview = null;
        var filled = new HashSet<FieldKey>();
        ChangeInBulk(() =>
        {
            foreach (var cell in cells.Values)
                if (ListOrderChoice(cell, order) is { } choice) { cell.Choose(choice); filled.Add(ReviewKey(cell)); }
        });
        ShowStatusText(FormatText("FilledByListOrder", filled.Count));
    }

    private bool InitialCheck(CandidateViewModel row, bool singleRelease) =>
        candidateChecks.TryGetValue(row.Key, out var saved) ? saved :
            SuggestMetadata && singleRelease && !row.HasTocMismatch &&
            row.Key.Provider != MetadataProviderIds.MusicCenter &&
            (row.Key.Provider != MetadataProviderIds.CdInfoMaster || row.Candidate.MatchKind == MetadataMatchKind.ExactDiscId) &&
            !candidateChecks.Any(check => check.Key.Provider == row.Key.Provider && check.Value);

    partial void OnSuggestMetadataChanged(bool value)
    {
        if (value)
        {
            syncingCandidates = true;
            try
            {
                foreach (var group in Candidates.GroupBy(row => row.Key.Provider))
                {
                    if (group.Any(row => row.IsChecked)) continue;
                    var eligible = group.Where(row => !row.HasTocMismatch).Take(2).ToArray();
                    if (eligible.Length == 1 && InitialCheck(eligible[0], singleRelease: true))
                        eligible[0].IsChecked = true;
                }
            }
            finally { syncingCandidates = false; }
        }
        RebuildMetadata();
    }

    partial void OnOnlyDifferencesChanged(bool value)
    {
        foreach (var cell in cells.Values) cell.SetDifferenceFilter(value);
        KeepSelectedTrack(() => OnPropertyChanged(nameof(VisibleTracks)));
        OnPropertyChanged(nameof(ComparisonRows));
    }

    internal MetadataCellViewModel? NextReviewCell()
    {
        var pending = ReviewCells(cell => cell.NeedsChoice).Concat(ReviewCells(cell => cell.ReviewRecommended)).ToArray();
        if (pending.Length == 0) return ReviewCell = lastReview = null;
        var index = Array.IndexOf(pending, lastReview);
        return ReviewCell = lastReview = pending[(index + 1) % pending.Length];
    }

    /// <summary>One genre shared by the whole disc is one decision, however many cells show it.</summary>
    private static FieldKey ReviewKey(MetadataCellViewModel cell) =>
        cell.GroupedGenre ? new FieldKey(MetadataField.TrackGenre) : cell.Key;

    private IEnumerable<MetadataCellViewModel> ReviewCells(Func<MetadataCellViewModel, bool> filter) =>
        cells.Values.Where(filter).GroupBy(ReviewKey)
            .Select(group => group.OrderBy(cell => cell.GroupedGenre && cell.Key.TrackNumber is null).First());

    private int PreferenceRank(MetadataField field, string provider)
    {
        var preference = field switch
        {
            MetadataField.Lyricist or MetadataField.Composer or MetadataField.Arranger => CreditPriority,
            MetadataField.Genre or MetadataField.TrackGenre => GenrePriority,
            _ => 0
        };
        var index = provider switch
        {
            MetadataProviderIds.MusicBrainz => 0,
            PlayerDiscData.ProviderId or "cdplayer-ini" => 1,
            MetadataProviderIds.FreedbJapanese => 2,
            _ => 3
        };
        if (preference == DesktopSettings.RecommendedFieldPriority)
        {
            var preferred = GenreNames.IsGenre(field) ? MetadataProviderIds.MusicCenter : MetadataProviderIds.MusicBrainz;
            if (provider == preferred) return -2;
            if (provider == MetadataProviderIds.CdInfoMaster) return -1;
            preference = 0;
        }
        return index == 3 ? 3 : Array.IndexOf(SourceOrders[preference > 0 ? preference - 1 : SourcePriority], index);
    }

    private void ApplySourceToColumn(FieldKey field, string provider)
    {
        var grouped = cells.GetValueOrDefault(field)?.GroupedGenre == true;
        ChangeInBulk(() =>
        {
            foreach (var cell in cells.Values)
            {
                if (cell.IsManual || (grouped ? !cell.GroupedGenre : cell.Key.Field != field.Field || cell.Key.TrackNumber is null)) continue;
                var choices = cell.SourceChoices.Where(choice => choice.Provider == provider && choice.Value.Length > 0)
                    .DistinctBy(choice => ComparisonKey(cell.Key.Field, choice.Value)).Take(2).ToArray();
                if (choices.Length == 1) cell.Choose(choices[0]);
            }
        });
    }

    private string ComparisonKey(MetadataField field, string value) =>
        MetadataComparison.Key(field, value, ignoreNameOrder: true, IgnoreVoiceCredit);

    /// <summary>How a source's value is written to tags and file names, as chosen in the settings.</summary>
    private Func<FieldKey, string, string> SavedSpelling()
    {
        var actors = voiceActors;
        var saving = VoiceCreditSaving;
        return (key, value) => !VoiceCredit.AppliesTo(key.Field) ? value : saving switch
        {
            VoiceCreditSaving.Add => VoiceCredit.Add(value, actors),
            VoiceCreditSaving.Remove => VoiceCredit.Remove(value),
            _ => value
        };
    }

    private void RebuildMetadata()
    {
        ReviewCell = lastReview = null;
        foreach (var row in Candidates) row.SetEvidence(toc, culture);
        var oldCover = CoverSource?.Id;
        var checkedRows = Candidates.Where(row => row.IsChecked).ToArray();
        comparedCandidates = checkedRows.Select(row => row.Comparable).ToArray();
        // Unchecked candidates count too: they are only evidence of who is a voice actor.
        voiceActors = VoiceCredit.Actors(Candidates.Select(row => row.Comparable));
        var primary = checkedRows.FirstOrDefault();
        var primaryChanged = !ReferenceEquals(primary, SelectedCandidate);
        syncingCandidates = true;
        try { SelectedCandidate = primary; }
        finally { syncingCandidates = false; }
        if (!primaryChanged && oldCover != CoverSource?.Id) StartCoverPreview(CoverSource);
        cells = [];
        MetadataCellViewModel Cell(MetadataField field, int? track = null, string? fallback = null)
        {
            var key = new FieldKey(field, track);
            var raw = comparedCandidates.Select(candidate => (Candidate: candidate, Value: candidate.Fields.GetValueOrDefault(key)))
                .Where(entry => !string.IsNullOrWhiteSpace(entry.Value)).ToArray();
            var sources = raw;
            if (field == MetadataField.ReleaseDate)
                sources = sources.Where(entry => !sources.Any(other => other.Value!.Length > entry.Value!.Length &&
                    other.Value.StartsWith(entry.Value + "-", StringComparison.Ordinal))).ToArray();
            string Display(string value, bool forOption = false) => field == MetadataField.TrackLength
                ? FormatDuration(value, precise: forOption) : GenreNames.ForField(field, value, JapaneseGenres);
            string ComparisonKey(string value) => this.ComparisonKey(field, value);
            var spelling = SavedSpelling();
            var sourceChoices = comparedCandidates.Select(candidate => (Candidate: candidate, Value: candidate.Fields.GetValueOrDefault(key)))
                .Select(entry => new MetadataChoice(string.IsNullOrWhiteSpace(entry.Value) ? "" : entry.Value,
                $"{Display(entry.Value ?? "", forOption: true)} · {ProviderName(entry.Candidate.Source.ProviderId)}", entry.Candidate.Id)
            {
                Provider = entry.Candidate.Source.ProviderId, Record = CandidateViewModel.RecordKey(entry.Candidate),
                Display = entry.Value is { Length: > 0 } value ? Display(value) : "—", Sources = [SourceBadge.For(entry.Candidate.Source.ProviderId)]
            }).ToArray();
            var options = sources.GroupBy(entry => ComparisonKey(entry.Value!), StringComparer.Ordinal)
                .Select(group =>
            {
                    var first = (SuggestMetadata ? group.OrderBy(entry => PreferenceRank(field, entry.Candidate.Source.ProviderId)) : group.AsEnumerable()).First();
                    var badges = group.Select(entry => SourceBadge.For(entry.Candidate.Source.ProviderId)).Distinct().ToArray();
                    return sourceChoices.First(choice => choice.CandidateId == first.Candidate.Id) with
                    {
                        Sources = badges,
                        Label = $"{Display(first.Value!, forOption: true)} · {string.Join(" / ", badges.Select(badge => badge.Name))}"
                    };
                }).ToArray();
            fieldChoices.TryGetValue(key, out var previous);
            var selection = previous?.Provider is { } provider ? sourceChoices.FirstOrDefault(option =>
                option.Provider == provider && option.Record == previous.Record && option.Value == previous.Value) : null;
            selection ??= options.Length == 1 ? options[0] : null;
            var uniqueVotes = sources.GroupBy(entry => entry.Candidate.Source.ProviderId).Select(group =>
                group.Select(entry => ComparisonKey(entry.Value!)).Distinct().Take(2).ToArray()).Where(values => values.Length == 1).ToArray();
            int Votes(MetadataChoice option) => uniqueVotes.Count(vote => vote[0] == ComparisonKey(option.Value));
            double Coverage(MetadataChoice option) => checkedRows.Where(row => row.Candidate.Id == option.CandidateId)
                .Select(row => row.CoverageRatio).FirstOrDefault();
            var recommendation = SuggestMetadata && options.Length > 1 ? options.OrderByDescending(option => SuggestionOrder switch
                {
                    1 => -PreferenceRank(field, option.Provider),
                    2 => Coverage(option),
                    _ => Votes(option)
                }).ThenBy(option => PreferenceRank(field, option.Provider)).First() : null;
            if (recommendation is not null)
                options = options.OrderBy(option => !ReferenceEquals(option, recommendation))
                    .ThenBy(option => PreferenceRank(field, option.Provider)).ToArray();
            var voteCount = recommendation is null ? 0 : Votes(recommendation);
            var providerCount = sources.Select(entry => entry.Candidate.Source.ProviderId).Distinct().Count();
            var consensus = voteCount >= 2 && voteCount * 2 > providerCount;
            var label = Text("Field" + field);
            var cell = new MetadataCellViewModel(key, track is int n ? $"{n:00} · {label}" : label, fallback ?? (comparedCandidates.Count == 0 ? "…" : "—"),
                Text("ChooseFieldValue"), options, sourceChoices, selection, recommendation, previous is { Provider: null } ? previous.Value : null,
                Text("ApplyManualEdit"), Text("UndoManualEdit"), source => FormatText("ApplyToColumn", source), Text("ManualSource"),
                Text(consensus ? "ReviewRecommended" : "SuggestedValue"),
                choice => ApplySourceToColumn(key, choice.Provider), ComparisonKey, JapaneseGenres, consensus,
                Text(comparedCandidates.Count == 0 ? "LookupNotStarted" : "NoSelectedSourceValue"),
                value => spelling(key, value));
            cell.SetDifferenceFilter(OnlyDifferences);
            cells[key] = cell;
            cell.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is not (nameof(MetadataCellViewModel.Selected) or nameof(MetadataCellViewModel.ManualValue))) return;
                if (cells.GetValueOrDefault(key) != cell) return;
                if (cell.ManualValue is { } edit) fieldChoices[key] = new(key, edit, null, null);
                else if (cell.Selected is { } chosen) fieldChoices[key] = new(key, chosen.Value, chosen.Provider, chosen.Record);
                else fieldChoices.Remove(key);
                if (DiscId.Length > 0) SetChoicesState("SavedChoiceDirty");
                if (!confirmingMajority) MetadataValuesChanged();
            };
            return cell;
        }

        var album = AlbumKeys.Select(field => Cell(field)).ToArray();
        AlbumFields = album[..3];
        var extras = new List<MetadataCellViewModel>(album.Skip(3));
        var disc = toc;
        var numbers = disc?.Tracks.Select(track => track.Number).ToArray() ?? comparedCandidates
            .SelectMany(candidate => candidate.Fields.Keys).Select(key => key.TrackNumber).OfType<int>().Distinct().Order().ToArray();
        Tracks = numbers.Select((number, i) =>
        {
            var duration = disc is null ? null : FormatDuration(disc.TrackDurationMilliseconds(i).ToString(CultureInfo.InvariantCulture));
            extras.Add(Cell(MetadataField.Isrc, number));
            extras.Add(Cell(MetadataField.TitleSort, number));
            extras.Add(Cell(MetadataField.ArtistSort, number));
            extras.Add(Cell(MetadataField.ComposerSort, number));
            return new TrackViewModel(number, Cell(MetadataField.TrackTitle, number), Cell(MetadataField.TrackArtist, number),
                Cell(MetadataField.Lyricist, number), Cell(MetadataField.Composer, number), Cell(MetadataField.Arranger, number), Cell(MetadataField.TrackGenre, number),
                Cell(MetadataField.TrackLength, number, duration)) { IsComplete = completedTracks.Contains(number) };
        }).ToArray();
        var genres = Tracks.Select(track => track.Genre).ToArray();
        if (genres.Length > 1 && genres.All(cell => cell.HasConflict))
        {
            IEnumerable<(Guid Source, string Key)> Signature(MetadataCellViewModel cell) => cell.SourceChoices
                .Select(choice => (choice.CandidateId, MetadataComparison.Key(MetadataField.TrackGenre, choice.Value)));
            var signature = Signature(genres[0]).ToArray();
            if (genres.All(cell => Signature(cell).SequenceEqual(signature)))
            {
                foreach (var cell in genres) cell.GroupedGenre = true;
                var albumGenre = cells[new(MetadataField.Genre)];
                if (albumGenre.HasConflict && Signature(albumGenre).SequenceEqual(signature))
                    albumGenre.GroupedGenre = true;
            }
        }
        AdditionalFields = extras.Where(cell => cell.Options.Count > 0 || cell.IsManual ||
            (comparedCandidates.Count > 0 && cell.Key.TrackNumber is null)).OrderByDescending(cell => cell.NeedsChoice).ToArray();
        AlbumDetailFields = AlbumFields.Concat(AdditionalFields).OrderByDescending(cell => cell.NeedsChoice).ToArray();
        OnPropertyChanged(nameof(AlbumDetailFields));
        OnPropertyChanged(nameof(VisibleCandidates));
        OnPropertyChanged(nameof(DifferentDiscNotice));
        OnPropertyChanged(nameof(AlbumFields));
        OnPropertyChanged(nameof(AdditionalFields));
        OnPropertyChanged(nameof(Tracks));
        KeepSelectedTrack(() => OnPropertyChanged(nameof(VisibleTracks)));
        OnPropertyChanged(nameof(Details));
        MetadataValuesChanged();
    }

    private string ProviderName(string provider) => provider switch
    {
        MetadataProviderIds.MusicBrainz => "MusicBrainz",
        MetadataProviderIds.FreedbJapanese => Text("FreedbProviderName"),
        MetadataProviderIds.CdInfoMaster => "CD Info Master",
        MetadataProviderIds.MusicCenter => "Music Center for PC",
        "cdplayer-ini" or "player-discdata" => "Player",
        _ => provider
    };

    private void MetadataValuesChanged()
    {
        OnPropertyChanged(nameof(HasMetadataConflicts));
        OnPropertyChanged(nameof(HasComparisons));
        OnPropertyChanged(nameof(DetailsPendingCount));
        OnPropertyChanged(nameof(HasDetailsPending));
        OnPropertyChanged(nameof(DetailsPendingBadge));
        OnPropertyChanged(nameof(DetailsButtonDescription));
        OnPropertyChanged(nameof(TrackListAlbum));
        OnPropertyChanged(nameof(MetadataReviewSummary));
        OnPropertyChanged(nameof(ReviewJumpTip));
        OnPropertyChanged(nameof(ReviewReasons));
        OnPropertyChanged(nameof(ShowConfirmMajority));
        ConfirmMajorityCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowFillByListOrder));
        FillByListOrderCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowUndoBulkChoices));
        UndoBulkChoicesCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(RecommendedCount));
        OnPropertyChanged(nameof(HasReviewItems));
        OnPropertyChanged(nameof(ComparisonRows));
        OnPropertyChanged(nameof(CanRememberChoices));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(AlbumSummary));
        OnPropertyChanged(nameof(SelectedTrackDetails));
        RefreshExportNames();
    }

    /// <summary>The chosen values as they are written to tags and file names.</summary>
    private ImmutableDictionary<FieldKey, FieldSelection> CurrentSelections() =>
        ConfirmedMetadata.SavedSpelling(ChosenSelections(), SavedSpelling());

    /// <summary>The chosen values exactly as their sources wrote them.</summary>
    private ImmutableDictionary<FieldKey, FieldSelection> ChosenSelections() => cells
        .Where(pair => pair.Value.ManualValue is not null || pair.Value.AppliedChoice is not null)
        .ToImmutableDictionary(pair => pair.Key, pair =>
        {
            if (pair.Value.ManualValue is { } edit) return new FieldSelection(edit, ValueOrigin.User, null);
            var value = pair.Value.AppliedChoice!;
            return new FieldSelection(value.Value, ValueOrigin.Provider, value.CandidateId);
        });

    private string? SelectedValue(MetadataField field) =>
        cells.GetValueOrDefault(new(field)) is { } cell ? cell.ManualValue ?? cell.AppliedChoice?.Value : null;

    public string MusicBrainzSubmitLabel => Text("MusicBrainzSubmitMenu");
    internal DiscToc? SubmissionToc => IsIdle && CDInfoWorks.Infrastructure.Metadata.MusicBrainz.MusicBrainzSubmission.CanSubmit(toc) ? toc : null;
    internal bool MusicBrainzKnowsDisc => Candidates.Any(row => row.Candidate.Source.ProviderId == MetadataProviderIds.MusicBrainz &&
        row.Candidate.MatchKind == MetadataMatchKind.ExactDiscId);

    /// <summary>The values currently shown to the user: their own edits first, otherwise the applied choice.
    /// The "CV." saving setting is for the user's own files, so a submission keeps the source's spelling.</summary>
    internal IReadOnlyDictionary<FieldKey, string> SubmissionValues() => cells
        .Select(pair => (pair.Key, Value: pair.Value.ManualValue ?? pair.Value.AppliedChoice?.Value))
        .Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
        .ToDictionary(pair => pair.Key, pair => pair.Value!);

    private static string FormatDuration(string value, bool precise = false)
    {
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var ms)) return "—";
        return precise
            ? FormattableString.Invariant($"{ms / 60_000}:{ms / 1000 % 60:00}.{ms % 1000:000}")
            : FormattableString.Invariant($"{ms / 60_000}:{ms / 1000 % 60:00}");
    }
}

