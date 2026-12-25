using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Domain.Ripping;
using CDInfoWorks.Desktop.Localization;
using CDInfoWorks.Infrastructure.Ripping;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Exporting;

namespace CDInfoWorks.Desktop.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private CultureInfo culture = UiStrings.ResolveCulture(null);
    private readonly ICdDriveService? drives;
    private readonly Func<IMetadataProvider>? providerFactory;
    private readonly Func<DiscToc, string>? identify;
    private readonly Action<string>? diagnostic;
    private readonly IMetadataProvider? freedbProvider;
    private readonly IMetadataProvider? cdInfoMasterProvider;
    private readonly ISecureRipper? ripper;
    private readonly IAccurateRipVerifier? verifier;
    private readonly Func<string, Task<string?>>? selectFolder;
    private readonly Func<string, Task<string?>>? selectRipLog;
    private CancellationTokenSource? operation;
    private DiscToc? toc;
    private string statusKey = "Status";
    private string? statusText;
    private int? httpStatusCode;
    private int? resultCount;
    private bool showOffsetMessage;
    private bool selectingDriveForScan;
    private RipResult? lastRip;
    private AccurateRipResult? verification;
    private string? verificationState;
    private IReadOnlyList<AccurateRipTrackResult>? directVerification;
    private bool preferDirectVerification;
    private readonly HashSet<int> completedTracks = [];
    private (string Provider, string State, int? Count)[] lookupResults = [];
    private readonly Dictionary<string, (string State, int? Count)> sourceStates = new(StringComparer.Ordinal);
    internal Action? CompletionSound { get; set; }
    internal Func<string?>? PlayerLocation { get; set; }
    /// <summary>Gets FFmpeg for Encoder settings, after asking the user.</summary>
    internal Func<bool, CancellationToken, Task<string>>? ProvisionEncoder { get; set; }
    /// <summary>Gets FFmpeg when saving needs it, after warning that none is set up.</summary>
    internal Func<bool, CancellationToken, Task<string>>? RequireEncoder { get; set; }
    internal bool SkipFfmpegStartupPrompt { get; set; }
    internal bool CheckForUpdates { get; set; } = true;
    internal DateTimeOffset? LastUpdateCheck { get; set; }
    internal string? SkippedUpdateVersion { get; set; }
    internal string? CdInfoMasterTermsAccepted { get; set; }
    internal string? CdInfoMasterTermsRequired { get; set; }
    internal FfmpegSetup? EncoderSetup { get; set; }
    internal Func<DriveId, DiscToc?, CancellationToken, Task>? EjectMediaAsync { get; set; }
    internal Action<CdDrive>? PlayerDriveChangeNotice { get; set; }

    public MainWindowViewModel() => ObserveCandidates();
    public MainWindowViewModel(ICdDriveService? drives, Func<IMetadataProvider> providerFactory,
        Func<DiscToc, string> identify, Action<string>? diagnostic = null,
        IMetadataProvider? freedbProvider = null, ISecureRipper? ripper = null, IAccurateRipVerifier? verifier = null,
        Func<string, Task<string?>>? selectFolder = null, Func<string, Task<string?>>? selectRipLog = null,
        FfmpegAlbumExporter? exporter = null, Func<CdDrive, CancellationToken, Task<int?>>? findOffset = null,
        Func<CdDrive, DiscToc, CancellationToken, Task<MetadataCandidate?>>? readPlayerMetadata = null,
        CDInfoWorks.Infrastructure.Metadata.CoverArtArchive? artwork = null,
        RepeatedReadRipper? directRipper = null, IMetadataProvider? cdInfoMasterProvider = null) : this()
    {
        this.drives = drives;
        this.providerFactory = providerFactory;
        this.identify = identify;
        this.diagnostic = diagnostic;
        this.freedbProvider = freedbProvider;
        this.cdInfoMasterProvider = cdInfoMasterProvider;
        this.ripper = ripper;
        this.verifier = verifier;
        this.selectFolder = selectFolder;
        this.selectRipLog = selectRipLog;
        this.exporter = exporter;
        this.findOffset = findOffset;
        this.readPlayerMetadata = readPlayerMetadata;
        this.artwork = artwork;
        this.directRipper = directRipper;
    }

    public string Title => "CD Info Works";
    public string Heading => Text("Heading");
    public string VersionLabel => "v" + typeof(MainWindowViewModel).Assembly.GetName().Version!.ToString(3);
    internal string Language => culture.Name;
    internal bool JapaneseGenres => culture.TwoLetterISOLanguageName == "ja";
    public string DiscDetailsLabel => Text("DiscDetailsLabel");
    public string CopyTocLabel => Text("CopyTocLabel");
    public string EjectDiscLabel => Text("EjectDisc");
    public string EncoderSettingsLabel => Text("EncoderSettingsLabel");
    public string TagEditorLabel => Text("TagEditorLabel");
    public string FileMenuLabel => Text("FileMenu");
    public string DiscMenuLabel => Text("DiscMenu");
    public string MetadataMenuLabel => Text("MetadataMenu");
    public string ToolsMenuLabel => Text("ToolsMenu");
    public string ExitMenuLabel => Text("ExitMenu");
    public string HelpMenuLabel => Text("HelpMenu");
    public string GuideLabel => Text("GuideMenu");
    public string AboutMenuLabel => Text("AboutMenu");
    public string UpdateMenuLabel => Text("UpdateMenu");
    private string? encoderSetupState;
    internal string? AutomaticallyInstalledFfmpeg => FindAutomaticFfmpeg(UseLocalAppDataForFfmpeg);
    internal string? FindAutomaticFfmpeg(bool useLocalAppData) => exporter?.AutomaticEncoder(useLocalAppData);
    internal string? FfmpegDownloadPath(bool useLocalAppData) => exporter?.FfmpegDownloadPath(useLocalAppData);
    public string EncoderSetupText => encoderSetupState is null || !FormatNeedsFfmpeg || !string.IsNullOrWhiteSpace(FfmpegPath) ? "" :
        FormatText(encoderSetupState, ExportFormats[ExportFormatIndex].Split(" (")[0].Split(" / ")[0]);
    internal void ShowEncoderSetupStatus(string? key)
    {
        encoderSetupState = key;
        OnPropertyChanged(nameof(EncoderSetupText));
        OnPropertyChanged(nameof(AutomaticallyInstalledFfmpeg));
    }
    public string Description => Text("Description");
    public string ScopeNotice => Text("ScopeNotice");
    public string LanguageLabel => Text("LanguageLabel");
    public string RefreshLabel => Text("RefreshLabel");
    public string ReadLabel => Text("ReadLabel");
    public string SearchLabel => Text("SearchLabel");
    public string FreedbLabel => Text("FreedbLabel");
    public string CdInfoMasterSearchLabel => Text("CdInfoMasterSearch");
    public string CdInfoMasterJanLabel => Text("CdInfoMasterJan");
    public string CdInfoMasterCatalogLabel => Text("CdInfoMasterCatalog");
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SearchCdInfoMasterCommand))] private string cdInfoMasterJan = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SearchCdInfoMasterCommand))] private string cdInfoMasterCatalog = "";
    public string OffsetLabel => Text("OffsetLabel");
    public string ByteSwapLabel => Text("ByteSwapLabel");
    public string VerifyLabel => Text("VerifyLabel");
    public bool HasAccurateRip => RippingFeatures.AccurateRip;
    public string LoadRipLabel => Text("LoadRipLabel");
    public string RipProgressText { get; private set; } = "";
    public double TrackRipPercent { get; private set; }
    public string TrackRipProgressText { get; private set; } = "";
    public bool IsTrackProgressIndeterminate { get; private set; }
    public string OverallProgressLabel => Text("OverallProgressLabel");
    public string CurrentTrackProgressLabel => Text("CurrentTrackProgressLabel");
    private string? ripStageText;
    public bool ShowRipProgress { get; private set; }
    public bool ShowBusyProgress => IsBusy && !ShowRipProgress;
    public double RipPercent { get; private set; }
    public string OutputFolder => lastRip is null ? "" : Path.GetDirectoryName(lastRip.LogPath) ?? "";
    public bool HasVerification => verification is not null || verificationState is not null || independentResults.Count > 0;
    public bool HasVerificationTracks => verification?.Tracks.Length > 0 || independentResults.Count > 0;
    public bool HasVerificationWarning => verification?.Status == VerificationStatus.Mismatch ||
        independentResults.Any(track => !track.Match);
    public bool HasVerificationFailure => verification?.Status == VerificationStatus.Mismatch || verificationState == "ErrorVerifyFile";
    public bool ShowVerificationNotice => HasVerificationWarning || verification?.Status is VerificationStatus.NotFound or VerificationStatus.Unavailable ||
        verificationState is "VerifyOffsetMissing" or "VerifyUnavailable" or "VerifyNoChecksums";
    public bool HasVerificationSuccess => !ShowVerificationNotice && !HasVerificationFailure &&
        (verification?.Status == VerificationStatus.Match || independentResults.Count > 0 && independentResults.All(track => track.Match));
    public string VerificationIcon => HasVerificationFailure ? "×" : ShowVerificationNotice ? "!" : HasVerificationSuccess ? "✓" : "ℹ";
    public string VerifyDetailsLabel => Text("VerifyDetailsLabel");
    public string VerificationSummary => string.Join("  |  ", new[] { IndependentSummary, AccurateRipSummary }.Where(text => text.Length > 0));
    private string AccurateRipSummary => verification is not null ? Text("Verify" + verification.Status) +
        (verification.Status is VerificationStatus.Match or VerificationStatus.Mismatch or VerificationStatus.NotFound
            ? $"  ·  {verification.Tracks.Count(track => track.Status == VerificationStatus.Match)}/{verification.Tracks.Length} {Text("VerifyMatchedTracks")}" : "") :
        verificationState is not null ? Text(verificationState) : "";
    public string VerificationText => string.Join("\n\n", new[] { IndependentDetails, AccurateRipDetails }.Where(text => text.Length > 0));
    private string AccurateRipDetails
    {
        get
        {
            if (verification is null || verification.Tracks.IsEmpty) return "";
            static bool HasCount(AccurateRipTrackResult track) => track.Confidence is not null &&
                track.Status is VerificationStatus.Match or VerificationStatus.Mismatch;
            var lines = verification.Tracks.Select(track => $"{track.TrackNumber:00}  {Text("Verify" + track.Status)}" +
                (HasCount(track) ? "  " + FormatText("DatabaseMatchCount", track.Confidence) : "") +
                (track.CrcV1 is uint v1 ? $"  v1 {v1:X8}" : "") +
                (track.CrcV2 is uint v2 ? $"  v2 {v2:X8}" : ""));
            var results = string.Join("\n", lines);
            return verification.Tracks.Any(HasCount) ? Text("DatabaseMatchExplanation") + "\n\n" + results : results;
        }
    }
    public string CancelLabel => Text("CancelLabel");
    public string DriveLabel => Text("DriveLabel");
    public string CandidatesLabel => Text("CandidatesLabel");
    public string DetailsLabel => Text("DetailsLabel");
    public string SelectionNotice => Text("SelectionNotice");
    public string TracksLabel => Text("TracksLabel");
    public string Status => ripStageText ?? statusText ?? (Text(statusKey) + (httpStatusCode is int code ? $" (HTTP {code})" :
        resultCount is int count ? $" ({count})" : "") + (showOffsetMessage ? " " + Text("StatusDirectVerifyUnavailable") : "") +
        (lookupResults.Length == 0 ? "" : "  " + string.Join("  /  ", lookupResults.Select(result =>
            $"{ProviderName(result.Provider)}  {Text(result.State)}{(result.Count is int n ? $" ({n})" : "")}"))));
    public bool IsIdle => !IsBusy;
    public ObservableCollection<CdDrive> Drives { get; } = [];
    public ObservableCollection<CandidateViewModel> Candidates { get; } = [];
    public MetadataCandidate? SelectedMetadata => SelectedCandidate?.Candidate;
    // Selection is a preview. No ConfirmedMetadata is constructed and no persistence service is registered.
    public ConfirmedMetadata? Confirmed => null;
    public string Details => SelectedCandidate is null ? Text("NoSelection") :
        string.Join("\n\n", Candidates.Where(row => row.IsChecked).Select(row => row.Describe(culture)));
    public string TrackListAlbum => SelectedValue(MetadataField.AlbumTitle) ?? Text("TracksLabel");
    public string TrackTitleColumn => Text("TrackTitleColumn");
    public string TrackArtistColumn => Text("TrackArtistColumn");
    public string TrackTimeColumn => Text("TrackTimeColumn");
    public bool HasToc => toc is not null;
    public string TocText
    {
        get
        {
            if (toc is not { } disc) return Text("NoToc");
            var rows = disc.Tracks.Select((track, i) =>
            {
                var length = disc.TrackLengthSectors(i);
                return FormattableString.Invariant($"{track.Number,-5:00} {track.StartLba,11} {track.StartLba + length - 1,11} {length,10}");
            });
            var header = $"{"Track",-5} {"Start LBA",11} {"End LBA",11} {"Sectors",10}";
            return string.Join(Environment.NewLine, rows.Prepend(header)
                .Append(FormattableString.Invariant($"Lead-out LBA: {disc.LeadOutLba}")));
        }
    }

    [ObservableProperty] private CdDrive? selectedDrive;
    [ObservableProperty] private CandidateViewModel? selectedCandidate;
    [ObservableProperty] private string discId = "";
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private string readOffset = "";
    [ObservableProperty] private bool swapSampleBytes;

    partial void OnReadOffsetChanged(string value) => VerifyCommand.NotifyCanExecuteChanged();

    partial void OnSelectedDriveChanged(CdDrive? oldValue, CdDrive? newValue)
    {
        var value = newValue;
        Trace(value is null ? "drive.cleared" : "drive.selected");
        if (value is not null && offsetDrive != value)
        {
            if (offsetDrive is not null) ReadOffset = "";
            offsetDrive = value;
        }
        if (selectingDriveForScan) return;
        operation?.Cancel();
        StopPlayback();
        ClearDisc();
        SetStatus(value is null ? "StatusChooseDrive" : "StatusDriveSelected");
        RefreshCommands();
        if (oldValue is not null && value is not null && oldValue.Id != value.Id)
            PlayerDriveChangeNotice?.Invoke(value);
    }
    partial void OnSelectedCandidateChanged(CandidateViewModel? value)
    {
        if (!syncingCandidates)
        {
            syncingCandidates = true;
            try { foreach (var row in Candidates) row.IsChecked = ReferenceEquals(row, value); }
            finally { syncingCandidates = false; }
            RebuildMetadata();
        }
        OnPropertyChanged(nameof(Details));
        OnPropertyChanged(nameof(SelectedMetadata));
        StartCoverPreview(CoverSource);
    }
    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(CanSeekPlayback));
        OnPropertyChanged(nameof(CanRememberChoices));
        OnPropertyChanged(nameof(CanChooseCover));
        OnPropertyChanged(nameof(CanImportCover));
        OnPropertyChanged(nameof(ShowBusyProgress));
        RefreshCommands();
    }

    private bool CanRefresh() => !IsBusy && drives is not null;
    private bool CanRead() => CanRefresh() && SelectedDrive is not null;
    private bool CanEjectDisc() => IsIdle && SelectedDrive is not null && EjectMediaAsync is not null;
    private bool CanSearch() => !IsBusy && toc is not null && DiscId.Length > 0 && providerFactory is not null;
    private void RefreshCommands()
    {
        RefreshDrivesCommand.NotifyCanExecuteChanged(); ReadDiscCommand.NotifyCanExecuteChanged(); EjectDiscCommand.NotifyCanExecuteChanged();
        SearchCommand.NotifyCanExecuteChanged(); CancelCommand.NotifyCanExecuteChanged();
        SearchFreedbCommand.NotifyCanExecuteChanged(); StartRipCommand.NotifyCanExecuteChanged(); VerifyCommand.NotifyCanExecuteChanged();
        SearchCdInfoMasterCommand.NotifyCanExecuteChanged();
        ConfirmMajorityCommand.NotifyCanExecuteChanged();
        FillByListOrderCommand.NotifyCanExecuteChanged();
        UndoBulkChoicesCommand.NotifyCanExecuteChanged();
        LoadRipCommand.NotifyCanExecuteChanged();
        ExportCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanRip));
        OnPropertyChanged(nameof(CanTogglePlayback));
        OnPropertyChanged(nameof(CanImportMusicCenter));
    }
    private void ClearDisc()
    {
        musicCenterImport = null;
        MusicCenterRecycleNotice = "";
        sourceStates.Clear();
        OnPropertyChanged(nameof(SourceStatuses));
        CdInfoMasterJan = CdInfoMasterCatalog = "";
        if (SelectedCandidate is null) ResetCover();
        ClearMetadataChoices();
        toc = null; DiscId = ""; ClearTrackCompletion(); Candidates.Clear();
        OnPropertyChanged(nameof(TocText));
        OnPropertyChanged(nameof(HasToc));
        OnPropertyChanged(nameof(CanImportCover));
        lastRip = null; ClearVerification();
        UseQualityLog(null, []);
        directVerification = null;
        preferDirectVerification = false;
        nameOverrides.Clear();
        EncodedFolder = "";
        RefreshExportNames();
        OnPropertyChanged(nameof(OutputFolder));
    }
    private void SetStatus(string key, int? statusCode = null, int? count = null, bool showDirectOffsetMessage = false)
    {
        lookupResults = [];
        statusText = null;
        statusKey = key;
        httpStatusCode = statusCode;
        resultCount = count;
        showOffsetMessage = showDirectOffsetMessage;
        OnPropertyChanged(nameof(Status));
    }

    /// <summary>Shows a message that is not tied to a disc operation, such as the result of an update.</summary>
    internal void ShowStatusText(string text)
    {
        SetStatus("Status");
        statusText = text;
        OnPropertyChanged(nameof(Status));
    }

    [RelayCommand(CanExecute = nameof(CanEjectDisc))]
    private Task EjectDiscAsync()
    {
        var drive = SelectedDrive!;
        return RunAsync("StatusEjectingDisc", async token =>
        {
            try
            {
                await EjectMediaAsync!(drive.Id, null, token);
                ClearDisc();
                SetStatus("StatusDiscEjected");
            }
            catch (CdDriveException ex)
            {
                TraceDriveError(ex);
                SetStatus("StatusManualEjectFailed");
            }
        }, stopPlayback: true);
    }

    private void SelectDriveForScan(CdDrive? drive)
    {
        selectingDriveForScan = true;
        try { SelectedDrive = drive; }
        finally { selectingDriveForScan = false; }
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshDrivesAsync() => RunAsync("StatusDrives", async token =>
    {
        var previous = SelectedDrive?.Id;
        var found = await drives!.DetectAsync(token);
        token.ThrowIfCancellationRequested();
        SelectDriveForScan(null);
        ClearDisc();
        Drives.Clear();
        foreach (var drive in found) Drives.Add(drive);
        if (found.Count == 0)
        {
            SetStatus("StatusNoDrives");
            return;
        }

        if (found.FirstOrDefault(drive => drive.Id == previous) is { } selected)
        {
            SelectDriveForScan(selected);
            await ReadFromDriveAsync(selected, token);
            return;
        }

        var hadReadError = false;
        foreach (var drive in found)
        {
            token.ThrowIfCancellationRequested();
            SelectDriveForScan(drive);
            try
            {
                await ReadFromDriveAsync(drive, token);
                return;
            }
            catch (CdDriveException ex)
            {
                TraceDriveError(ex);
                hadReadError |= ex.Error != CdDriveError.NoMedia;
            }
        }

        token.ThrowIfCancellationRequested();
        SetStatus(hadReadError ? "StatusDriveScanFailed" : "StatusAllDrivesEmpty");
    }, stopPlayback: true);

    [RelayCommand(CanExecute = nameof(CanRead))]
    private Task ReadDiscAsync()
    {
        var drive = SelectedDrive!;
        return RunAsync("StatusReading", async token =>
        {
            ClearDisc();
            await ReadFromDriveAsync(drive, token);
        }, stopPlayback: true);
    }

    private async Task ReadFromDriveAsync(CdDrive drive, CancellationToken token)
    {
        SetStatus("StatusReading");
        Trace("read.start");
        await Task.Yield();
        token.ThrowIfCancellationRequested();
        var read = drives!.ReadTocAsync(drive.Id, token);
        using var delayCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var delay = Task.Delay(TimeSpan.FromSeconds(5), delayCancellation.Token);
        if (await Task.WhenAny(read, delay) != read && !token.IsCancellationRequested)
        {
            SetStatus("StatusDriveWaiting");
            Trace("read.waiting");
        }
        delayCancellation.Cancel();
        var result = await read;
        token.ThrowIfCancellationRequested();
        await AcceptDiscTocAsync(drive, result, token);
    }

    private async Task<bool> AcceptDiscTocAsync(CdDrive drive, DiscToc result, CancellationToken token)
    {
        toc = result;
        OnPropertyChanged(nameof(TocText));
        OnPropertyChanged(nameof(HasToc));
        Trace("read.completed");
        DiscId = identify!(result);
        RestoreMetadataChoices();
        RebuildMetadata();
        SetStatus("StatusRead");
        var localMetadata = LoadDriveDefaultsAsync(drive, result, token);
        await Task.WhenAll(localMetadata, SearchAfterTocAsync(result, token, localMetadata: localMetadata));
        return await localMetadata;
    }

    [RelayCommand(CanExecute = nameof(CanSearch))]
    private Task SearchAsync() => SearchProviderAsync(MetadataProviderIds.MusicBrainz, providerFactory!, "StatusSearching");

    private bool CanSearchFreedb() => !IsBusy && toc is not null && DiscId.Length > 0 && freedbProvider is not null;
    [RelayCommand(CanExecute = nameof(CanSearchFreedb))]
    private Task SearchFreedbAsync() => SearchProviderAsync(MetadataProviderIds.FreedbJapanese, () => freedbProvider!, "StatusSearchingFreedb");

    private bool CanSearchCdInfoMaster() => IsIdle && cdInfoMasterProvider is not null &&
        (toc is not null || !string.IsNullOrWhiteSpace(CdInfoMasterJan) || !string.IsNullOrWhiteSpace(CdInfoMasterCatalog));

    [RelayCommand(CanExecute = nameof(CanSearchCdInfoMaster))]
    private Task SearchCdInfoMasterAsync() => SearchProviderAsync(MetadataProviderIds.CdInfoMaster, () => cdInfoMasterProvider!,
        "CdInfoMasterSearching", CdInfoMasterQuery(toc, Optional(CdInfoMasterJan), Optional(CdInfoMasterCatalog)));

    private static string? Optional(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private MetadataQuery CdInfoMasterQuery(DiscToc? disc, string? jan = null, string? catalog = null)
    {
        if (disc is null || jan is not null || catalog is not null) return new(disc, jan, catalog, null);
        var candidates = Candidates.Where(row => !row.HasTocMismatch && row.Key.Provider != MetadataProviderIds.CdInfoMaster).ToArray();
        var selected = candidates.Where(row => row.IsChecked).ToArray();
        var sources = selected.Length > 0 ? selected : candidates.Where(row => row.Candidate.MatchKind == MetadataMatchKind.ExactDiscId).ToArray();
        return new(disc, Hint(MetadataField.Barcode), Hint(MetadataField.CatalogNumber), null);

        string? Hint(MetadataField field)
        {
            var values = sources.Select(row => row.Comparable.Fields.GetValueOrDefault(new(field))).OfType<string>()
                .Select(value => value.Normalize(System.Text.NormalizationForm.FormKC).Trim()).Where(value => field == MetadataField.Barcode
                    ? value.Length is >= 8 and <= 14 && value.All(char.IsAsciiDigit)
                    : value.Length is > 0 and <= 64 && !value.Any(char.IsControl) && value.Any(char.IsAsciiLetterOrDigit))
                .DistinctBy(value => MetadataComparison.Key(field, value)).Take(2).ToArray();
            return values is [var value] ? value : null;
        }
    }

    private Task SearchProviderAsync(string id, Func<IMetadataProvider> createProvider, string status, MetadataQuery? query = null)
    {
        query ??= new(toc, null, null, null);
        return RunAsync(status, async token =>
        {
            SetSourceLookup(id, "AutoLookupRunning");
            try
            {
                var provider = createProvider();
                var results = await provider.SearchAsync(query, token);
                token.ThrowIfCancellationRequested();
                ReplaceProviderCandidates(id, results);
                SetStatus(results.Count == 0 ? "StatusEmpty" : "StatusFound", count: results.Count == 0 ? null : results.Count);
                SetSourceLookup(id, results.Count == 0 ? "AutoLookupNoResult" : "AutoLookupResults", results.Count);
            }
            catch (MetadataProviderException error)
            {
                if (id == MetadataProviderIds.CdInfoMaster && error.Error is MetadataProviderError.Configuration or MetadataProviderError.InvalidResponse)
                {
                    SetStatus("CdInfoMasterApiUnavailable", error.StatusCode);
                    SetSourceLookup(id, "CdInfoMasterNotReady");
                    return;
                }
                SetSourceLookup(id, "AutoLookupFailed");
                throw;
            }
            catch (OperationCanceledException) { SetSourceLookup(id, "StatusCancelled"); throw; }
        });
    }

    private void ReplaceProviderCandidates(string providerId, IReadOnlyList<MetadataCandidate> results, bool checkOnImport = false)
    {
        var incoming = results.Select(candidate => new CandidateViewModel(candidate)).ToArray();
        foreach (var row in incoming) row.SetEvidence(toc, culture);
        var eligible = incoming.Count(row => !row.HasTocMismatch);
        foreach (var row in incoming)
        {
            row.IsChecked = checkOnImport ? !row.HasTocMismatch : InitialCheck(row, eligible == 1);
            if (checkOnImport) candidateChecks[row.Key] = row.IsChecked;
        }
        ChangeCandidateRows(() =>
        {
            for (var i = Candidates.Count - 1; i >= 0; i--)
                if (Candidates[i].Candidate.Source.ProviderId == providerId) Candidates.RemoveAt(i);
            foreach (var row in incoming) Candidates.Add(row);
        });
    }

    private async Task SearchAfterTocAsync(DiscToc disc, CancellationToken token, bool explicitLookup = false, Task? localMetadata = null)
    {
        if ((!explicitLookup && !AutoLookupMusicBrainz && !AutoLookupFreedb && !AutoLookupCdInfoMaster) || DiscId.Length == 0) return;
        SetStatus("AutoLookupRunning");
        var lookups = new List<Task<(string Provider, string State, IReadOnlyList<MetadataCandidate>? Results)>>(2);
        if (explicitLookup || AutoLookupMusicBrainz)
            lookups.Add(FetchAsync(MetadataProviderIds.MusicBrainz, providerFactory));
        if (explicitLookup || AutoLookupFreedb)
            lookups.Add(FetchAsync(MetadataProviderIds.FreedbJapanese, freedbProvider is null ? null : () => freedbProvider));
        var summary = await Task.WhenAll(lookups);
        token.ThrowIfCancellationRequested();
        foreach (var row in summary)
            if (row.Results is not null) ReplaceProviderCandidates(row.Provider, row.Results);
        if (AutoLookupCdInfoMaster && cdInfoMasterProvider is not null)
        {
            if (localMetadata is not null) await localMetadata;
            token.ThrowIfCancellationRequested();
            var master = await FetchAsync(MetadataProviderIds.CdInfoMaster, () => cdInfoMasterProvider, CdInfoMasterQuery(disc));
            token.ThrowIfCancellationRequested();
            if (master.Results is not null) ReplaceProviderCandidates(master.Provider, master.Results);
            summary = [.. summary, master];
        }
        SetStatus("AutoLookupFinished");
        lookupResults = summary.Select(row => (row.Provider, row.State, row.Results?.Count)).ToArray();
        OnPropertyChanged(nameof(Status));

        async Task<(string Provider, string State, IReadOnlyList<MetadataCandidate>? Results)> FetchAsync(
            string providerId, Func<IMetadataProvider>? create, MetadataQuery? query = null)
        {
            if (create is null)
            {
                SetSourceLookup(providerId, "AutoLookupSkipped");
                return (providerId, "AutoLookupSkipped", null);
            }
            SetSourceLookup(providerId, "AutoLookupRunning");
            try
            {
                var provider = create();
                var results = await provider.SearchAsync(query ?? new(disc, null, null, null), token);
                token.ThrowIfCancellationRequested();
                var state = results.Count == 0 ? "AutoLookupNoResult" : "AutoLookupResults";
                SetSourceLookup(providerId, state, results.Count);
                return (providerId, state, results);
            }
            catch (MetadataProviderException ex)
            {
                Trace($"metadata.error:{ex.Error}:{ex.StatusCode}");
                var state = providerId == MetadataProviderIds.CdInfoMaster &&
                    ex.Error is MetadataProviderError.Configuration or MetadataProviderError.InvalidResponse ? "CdInfoMasterNotReady" :
                    "AutoLookupFailed";
                SetSourceLookup(providerId, state);
                return (providerId, state, null);
            }
            catch (OperationCanceledException) { SetSourceLookup(providerId, "StatusCancelled"); throw; }
        }
    }

    private void SetSourceLookup(string provider, string status, int? count = null)
    {
        sourceStates[provider] = (status, count);
        OnPropertyChanged(nameof(SourceStatuses));
    }

    private void SetPlayerLookup(string status) => SetSourceLookup(PlayerDiscData.ProviderId, status, status == "AutoLookupResults" ? 1 : null);

    public IReadOnlyList<MetadataLookupBadge> SourceStatuses =>
        new[] { PlayerDiscData.ProviderId, MetadataProviderIds.MusicBrainz, MetadataProviderIds.FreedbJapanese, MetadataProviderIds.CdInfoMaster }
            .Where(provider => provider != MetadataProviderIds.CdInfoMaster || cdInfoMasterProvider is not null)
            .Select(provider =>
            {
                var (state, count) = sourceStates.GetValueOrDefault(provider, ("LookupNotStarted", (int?)null));
                return new MetadataLookupBadge(SourceBadge.For(provider), Text(state) + (count is > 0 ? $" ({count})" : ""));
            }).ToArray();

    private Task RipWavAsync()
    {
        var disc = toc!;
        var drive = SelectedDrive!;
        return RunAsync("StatusChooseRipFolder", async token =>
        {
            MusicCenterRecycleNotice = "";
            var imported = SelectedMusicCenterImport(comparedCandidates);
            if (comparedCandidates.Any(candidate => candidate.Source.ProviderId == MetadataProviderIds.MusicCenter) && HasMetadataConflicts)
            { SetStatus("ConflictNotice"); return; }
            int? offset = null;
            if (!string.IsNullOrWhiteSpace(ReadOffset))
            {
                if (!TryReadOffset(out var value))
                { SetStatus("ErrorRipOffset"); return; }
                offset = value;
            }
            var folder = await GetOutputFolderAsync("StatusChooseRipFolder", token);
            if (folder is null) return;

            SetStatus("StatusRipping");
            var settings = CreateReadSettings(offset);
            var request = new RipRequest(drive.Id, disc, [.. disc.Tracks.Select(t => t.Number)], settings, folder)
                { DriveName = drive.DisplayName, IndependentTest = IndependentTest, AutoVerify = AutoVerify, SaveAlbumLogs = SaveAlbumLogs,
                    TrackTags = MusicCenterWavTags() };
            var progress = TrackProgress(disc, "StatusRipping", request.IndependentTest, token);
            var saved = false;
            try
            {
                var completed = await ripper!.RipAsync(request, progress, token);
                if (completed.Status != RipStatus.Completed)
                {
                    SetStatus(completed.Status == RipStatus.Cancelled ? "StatusCancelled" : "ErrorRip");
                    return;
                }
                lastRip = completed;
                MarkSavedTracks(lastRip.Tracks.Select(track => track.TrackNumber), OutputFolder);
                saved = true;
                preferDirectVerification = false;
                ClearVerification();
                UseQualityLog(lastRip.QualityLogPath, lastRip.IndependentResults);
                OnPropertyChanged(nameof(OutputFolder));
                RefreshExportNames();
                SetStatus(!HasAccurateRip ? "StatusWavSaved" :
                    offset is null && !TryReadOffset(out _) ? "StatusRippedWithoutOffset" : "StatusRipped");
                EndRipProgress();
                await VerifyAfterSaveAsync(disc, lastRip, null, token);
                await NotifyRipCompletedAsync(drive, disc, token);
                await OfferMusicCenterRecycleAsync(imported, completed.Tracks.Select(track => track.PcmPath).ToArray(), token);
            }
            catch (IOException ex) when (ex is not CdDriveException)
            {
                ShowFailureLog(ex);
                Trace($"rip.error:{ex.GetType().Name}");
                SetStatus("ErrorRip");
            }
            finally
            {
                EndRipProgress();
                if (!saved) ClearTrackCompletion();
            }
        }, stopPlayback: true);
    }

    private async Task NotifyRipCompletedAsync(CdDrive drive, DiscToc disc, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        if (PlayCompletionSound) CompletionSound?.Invoke();
        if (!EjectAfterRip || EjectMediaAsync is null) return;
        try { await EjectMediaAsync(drive.Id, disc, token); }
        catch (CdDriveException ex) { TraceDriveError(ex); SetStatus("StatusEjectFailed"); }
    }

    private IProgress<RipProgress> TrackProgress(DiscToc disc, string key, bool independent, CancellationToken token)
    {
        ClearTrackCompletion();
        UpdateRipProgress(true, 0, 0);
        var firstLba = disc.Tracks[0].StartLba;
        var sectors = disc.LeadOutLba - firstLba;
        var starts = disc.Tracks.ToDictionary(track => track.Number, track => track.StartLba - firstLba);
        return new Progress<RipProgress>(p =>
        {
            if (!ShowRipProgress || token.IsCancellationRequested || statusKey != key)
                return;
            if (p.Stage == RipProgressStage.Saving)
            {
                UpdateRipProgress(true, 99, 100, Text("ProgressSaving"));
                return;
            }
            if (!starts.TryGetValue(p.TrackNumber, out var start)) return;
            if (p.TrackComplete && completedTracks.Add(p.TrackNumber))
                foreach (var track in Tracks.Where(track => track.Number == p.TrackNumber)) track.IsComplete = true;
            var percent = p.Stage == RipProgressStage.WritingTags ? RipPercent :
                Math.Clamp((start + p.SectorsRead) * 100d / sectors, 0, 100);
            if (independent && p.Stage != RipProgressStage.WritingTags) percent = (percent + (p.TestPass ? 0 : 100)) / 2;
            var waiting = !p.TrackComplete && p.Stage is RipProgressStage.Encoding or RipProgressStage.WritingTags;
            var trackPercent = p.TotalSectors > 0 ? Math.Clamp(p.SectorsRead * 100d / p.TotalSectors, 0, 100) : 0;
            var phase = p.Stage switch
            {
                _ when p.TrackComplete => "ProgressTrackComplete",
                RipProgressStage.WritingTags => "ProgressWritingTags",
                RipProgressStage.Encoding => "ProgressEncoding",
                _ when p.TestPass => "ProgressTestRead",
                _ => "ProgressRead"
            };
            var trackLabel = FormatText("ProgressTrackNumber", p.TrackNumber, disc.Tracks.Length);
            var titleCell = Tracks.FirstOrDefault(row => row.Number == p.TrackNumber)?.Title;
            var title = titleCell?.ManualValue ?? titleCell?.AppliedChoice?.Value;
            if (!string.IsNullOrWhiteSpace(title)) trackLabel += " · " + title;
            UpdateRipProgress(true, Math.Clamp(percent, RipPercent, 99), trackPercent, $"{Text(phase)} · {trackLabel}", waiting);
        });
    }

    private void ClearTrackCompletion()
    {
        completedTracks.Clear();
        foreach (var track in Tracks) track.IsComplete = false;
    }

    private void MarkSavedTracks(IEnumerable<int> trackNumbers, string folder)
    {
        completedTracks.Clear();
        completedTracks.UnionWith(trackNumbers);
        foreach (var track in Tracks) track.IsComplete = completedTracks.Contains(track.Number);
        LastSavedFolder = folder;
        SavedFolderNote = "";
    }

    private void EndRipProgress() => UpdateRipProgress(false, 0, 0);

    private void UpdateRipProgress(bool visible, double percent, double trackPercent, string? stage = null, bool indeterminate = false)
    {
        ShowRipProgress = visible;
        RipPercent = percent;
        RipProgressText = visible ? $"{Math.Floor(percent):0}%" : "";
        TrackRipPercent = trackPercent;
        TrackRipProgressText = visible && !indeterminate ? $"{Math.Floor(trackPercent):0}%" : "";
        IsTrackProgressIndeterminate = indeterminate;
        if (ripStageText != stage)
        {
            ripStageText = stage;
            OnPropertyChanged(nameof(Status));
        }
        OnPropertyChanged(nameof(ShowRipProgress));
        OnPropertyChanged(nameof(ShowBusyProgress));
        OnPropertyChanged(nameof(RipPercent));
        OnPropertyChanged(nameof(RipProgressText));
        OnPropertyChanged(nameof(TrackRipPercent));
        OnPropertyChanged(nameof(TrackRipProgressText));
        OnPropertyChanged(nameof(IsTrackProgressIndeterminate));
    }

    private bool TryReadOffset(out int offset) => TryParseReadOffset(ReadOffset, out offset);

    internal static bool TryParseReadOffset(string text, out int offset) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out offset) &&
        offset is >= -DriveReadSettings.MaximumOffsetSamples and <= DriveReadSettings.MaximumOffsetSamples;

    private bool CanLoadRip() => !IsBusy && toc is not null && RepeatedReadRipper.Supports(toc) && selectRipLog is not null;
    [RelayCommand(CanExecute = nameof(CanLoadRip))]
    private Task LoadRipAsync()
    {
        var disc = toc!;
        return RunAsync("StatusChooseRipLog", async token =>
        {
            var path = await selectRipLog!(Text("StatusChooseRipLog"));
            token.ThrowIfCancellationRequested();
            if (path is null) { SetStatus("StatusCancelled"); return; }
            try
            {
                var loaded = await RipLogReader.ReadAsync(path, disc, token);
                token.ThrowIfCancellationRequested();
                lastRip = loaded;
                preferDirectVerification = false;
                ClearVerification();
                UseQualityLog(loaded.QualityLogPath, loaded.IndependentResults);
                OnPropertyChanged(nameof(OutputFolder));
                RefreshExportNames();
                SetStatus(!HasAccurateRip ? "StatusSavedWavLoaded" :
                    loaded.AppliedReadOffsetSamples is not null ? "StatusLoadedRip" : "StatusLoadedRipWithoutOffset");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
            { SetStatus("ErrorRipLog"); }
        });
    }

    private bool CanVerify() => HasAccurateRip && !IsBusy && toc is not null && verifier is not null && (preferDirectVerification
        ? directVerification is not null
        : lastRip is not null && (lastRip.AppliedReadOffsetSamples is not null || TryReadOffset(out _)));
    [RelayCommand(CanExecute = nameof(CanVerify))]
    private Task VerifyAsync()
    {
        var disc = toc!;
        return RunAsync(null, token => VerifyResultAsync(disc, preferDirectVerification ? null : lastRip,
            preferDirectVerification ? directVerification : null, token));
    }

    private Task VerifyAfterSaveAsync(DiscToc disc, RipResult? rip, IReadOnlyList<AccurateRipTrackResult>? sums, CancellationToken token)
    {
        if (!HasAccurateRip) return Task.CompletedTask;
        if (AutoVerify) return VerifyResultAsync(disc, rip, sums, token);
        ClearVerification("VerifyAutoDisabled");
        return Task.CompletedTask;
    }

    private async Task VerifyResultAsync(DiscToc disc, RipResult? rip, IReadOnlyList<AccurateRipTrackResult>? sums, CancellationToken token)
    {
        if (!HasAccurateRip) return;
        if (verifier is null)
        {
            PersistVerification(null, "verification-service-unavailable", null, sums);
            return;
        }
        if (rip is { AppliedReadOffsetSamples: null } && TryReadOffset(out var offset))
            rip = rip with { VerificationReadOffsetSamples = offset };
        if (sums is null && (rip is null || (rip.AppliedReadOffsetSamples ?? rip.VerificationReadOffsetSamples) is null))
        {
            var known = rip is null && preferDirectVerification && directOffsetKnown;
            ClearVerification(known ? "VerifyNoChecksums" : "VerifyOffsetMissing");
            PersistVerification(null, known ? "accuraterip-pcm-window-unavailable" : "offset-not-configured", null, null);
            return;
        }
        ClearVerification("StatusVerifying");
        try
        {
            var result = sums is null ? await verifier.VerifyAsync(disc, rip!, token) :
                await verifier.VerifyChecksumsAsync(disc, sums, token);
            token.ThrowIfCancellationRequested();
            verification = result;
            verificationState = null;
            RefreshVerification();
            PersistVerification(result, null, rip?.VerificationReadOffsetSamples, sums);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            ClearVerification("VerifyCancelled");
            PersistVerification(null, "verification-cancelled", rip?.VerificationReadOffsetSamples, sums);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or HttpRequestException)
        {
            ClearVerification("ErrorVerifyFile");
            PersistVerification(null, "invalid-or-unreadable-pcm", rip?.VerificationReadOffsetSamples, sums);
        }
    }

    private void ClearVerification(string? state = null)
    {
        verification = null;
        verificationState = state;
        RefreshVerification();
    }

    private void RefreshVerification()
    {
        OnPropertyChanged(nameof(HasVerification));
        OnPropertyChanged(nameof(HasVerificationTracks));
        OnPropertyChanged(nameof(HasVerificationWarning));
        OnPropertyChanged(nameof(HasVerificationFailure));
        OnPropertyChanged(nameof(ShowVerificationNotice));
        OnPropertyChanged(nameof(HasVerificationSuccess));
        OnPropertyChanged(nameof(VerificationIcon));
        OnPropertyChanged(nameof(VerificationSummary));
        OnPropertyChanged(nameof(VerificationText));
    }

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel() => operation?.Cancel();

    private async Task RunAsync(string? status, Func<CancellationToken, Task> action, bool stopPlayback = false)
    {
        if (IsBusy) return;
        using var cts = new CancellationTokenSource();
        operation = cts; IsBusy = true;
        if (status is not null) SetStatus(status);
        try
        {
            if (stopPlayback) await FinishPlaybackAsync();
            cts.Token.ThrowIfCancellationRequested();
            await action(cts.Token);
        }
        catch (OperationCanceledException ex) { ShowFailureLog(ex); Trace("operation.cancelled"); SetStatus("StatusCancelled"); }
        catch (MetadataProviderException ex) { Trace($"metadata.error:{ex.Error}:{ex.StatusCode}"); SetStatus("Error" + ex.Error, ex.StatusCode); }
        catch (CdDriveException ex) { ShowFailureLog(ex); TraceDriveError(ex); SetStatus("DriveError" + ex.Error); }
        catch (NotSupportedException ex) { ShowFailureLog(ex); SetStatus("ErrorUnsupported"); }
        catch (Exception ex) { ShowFailureLog(ex); Trace($"operation.error:{ex.GetType().Name}"); SetStatus("ErrorUnexpected"); }
        finally { operation = null; IsBusy = false; }
    }

    internal string Text(string key) => UiStrings.Get(key, culture);
    internal string FormatText(string key, params object?[] arguments) => UiStrings.Format(key, culture, arguments);
    private void TraceDriveError(CdDriveException ex) => Trace($"drive.error:{ex.Error}:{ex.NativeErrorCode}");
    private void Trace(string code)
    {
        // Only application-defined event codes; no URLs, metadata, paths or exception messages.
        try { diagnostic?.Invoke(code); } catch { /* Diagnostics must not break the UI. */ }
    }
    [RelayCommand]
    private void ToggleLanguage() => SetLanguage(JapaneseGenres ? "en" : "ja");

    private void SetLanguage(string? language)
    {
        var next = UiStrings.ResolveCulture(language);
        if (Equals(culture, next)) return;
        culture = next;
        RebuildMetadata();
        KeepSelectedTrack(() => OnPropertyChanged(string.Empty));
    }
}
