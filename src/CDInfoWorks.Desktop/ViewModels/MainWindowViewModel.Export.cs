using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Application.Metadata;
using CDInfoWorks.Desktop.Settings;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Encoding;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Domain.Ripping;
using CDInfoWorks.Infrastructure.Exporting;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Ripping;

namespace CDInfoWorks.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly FfmpegAlbumExporter? exporter;
    private readonly RepeatedReadRipper? directRipper;
    private readonly Func<CdDrive, CancellationToken, Task<int?>>? findOffset;
    private readonly Func<CdDrive, DiscToc, CancellationToken, Task<MetadataCandidate?>>? readPlayerMetadata;
    internal string? PlayerDiscId => PlayerDiscData.DiscId(toc);
    private CdDrive? offsetDrive;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsWavSelected), nameof(CanRip), nameof(CanCustomizeTrackNames), nameof(EncoderSetupText))]
    [NotifyCanExecuteChangedFor(nameof(StartRipCommand), nameof(ExportCommand))]
    private int exportFormatIndex;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CoverEmbedStatus))] private bool includeCover = true;
    [ObservableProperty] private bool autoVerify = true;
    [ObservableProperty] private bool autoLookupMusicBrainz;
    [ObservableProperty] private bool autoLookupFreedb;
    [ObservableProperty] private bool autoLookupCdInfoMaster = true;
    [ObservableProperty] private bool autoLookupPlayer = true;
    [ObservableProperty] private bool playCompletionSound;
    [ObservableProperty] private bool ejectAfterRip;
    [ObservableProperty] private string lamePath = "";
    [ObservableProperty] private string outputDirectory = "";
    [ObservableProperty] private string lastSavedFolder = "";
    internal Action<string>? RememberOutputDirectory { get; set; }
    private AudioEncodingOptions encoding = AudioEncodingOptions.Default;
    internal AudioEncodingOptions EncodingOptions => encoding;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(EncoderSetupText))]
    private string ffmpegPath = DesktopPaths.EnvironmentValue("FFMPEG") ?? "";
    internal bool UseLocalAppDataForFfmpeg { get; private set; }
    [ObservableProperty] private string encodedFolder = "";
    [ObservableProperty] private string albumTemplate = ExportNaming.DefaultFolder;
    [ObservableProperty] private string trackTemplate = ExportNaming.DefaultTrack;
    internal bool UseFullWidthFileNameCharacters { get; private set; }
    private readonly Dictionary<int, string> nameOverrides = [];
    private bool updatingNames;
    private string themeId = DesktopThemes.ClassicBlue;
    public string ThemeId => themeId;

    public IReadOnlyList<string> ExportFormats { get; } = ["FLAC (.flac)", "ALAC (.m4a)", "MP3 / LAME (.mp3)", "AAC-LC (.m4a)",
        "WAV (.wav)", "WMA Standard (.wma)", "CUE + WAV", "CUE + FLAC", "WMA Lossless (.wma)"];
    public bool IsWavSelected => ExportFormatIndex == DesktopSettings.WavFormatIndex;
    public bool CanCustomizeTrackNames => !IsWavSelected && !DesktopSettings.IsCueFormat(ExportFormatIndex);
    public bool CanRip => !IsBusy && SelectedDrive is not null && toc is { } disc && RepeatedReadRipper.Supports(disc) &&
        selectFolder is not null && (IsWavSelected ? ripper is not null :
            SelectedEncodingFormat is not null && directRipper is not null && exporter is not null);
    public ObservableCollection<ExportTrackName> ExportNames { get; } = [];
    public string ExportPanelLabel => Text("ExportPanelLabel");
    public string SettingsLabel => Text("SettingsLabel");
    public string ExportLabel => Text("ExportLabel");
    public string StartRipLabel => Text("StartRipLabel");
    public string ExportNamesLabel => Text("ExportNamesLabel");
    public string CoverLabel => Text("CoverLabel");
    public string FfmpegHint => Text("FfmpegHint");
    public string AlbumTemplateLabel => Text("AlbumTemplateLabel");
    public string TrackTemplateLabel => Text("TrackTemplateLabel");
    public string NamingTokensLabel => Text("NamingTokensLabel");
    public string ResetNamesLabel => Text("ResetNamesLabel");
    public string OpenSavedFolderLabel => Text("OpenSavedFolderLabel");
    public string OpenSavedFolderInTagsLabel => Text("OpenSavedFolderInTags");
    public string SavedPathLabel => Text("SavedPath");
    public string ExportTip => Text("ExportTip");
    public string VerifyTip => Text("VerifyTip");
    [ObservableProperty] private string savedFolderNote = "";
    public string TagPreviewLabel => Text("TagPreviewLabel");
    public string TagPreviewText
    {
        get
        {
            if (IsWavSelected)
                return string.Join("\n", new[] { OutputDirectory, "CDInfoWorks-…", Text("WavPreviewNote") }
                    .Concat(Tracks.Select(track => $"Track{track.Number:00}.wav")).Where(line => line.Length > 0));
            if (HasMetadataConflicts) return ConflictNotice;
            var selections = CurrentSelections();
            var format = SelectedEncodingFormat ?? AudioFormat.Flac;
            var extension = FfmpegAlbumExporter.Format(format).Extension;
            try
            {
                var folder = ExportNaming.AlbumPath(AlbumTemplate, null, format, ExportNames.Count, selections, JapaneseGenres,
                    UseFullWidthFileNameCharacters);
                if (DesktopSettings.IsCueFormat(ExportFormatIndex))
                {
                    var (audio, cue) = FfmpegAlbumExporter.ImageNames(folder, format);
                    return string.Join("\n", Path.Combine(OutputDirectory, folder), audio, cue);
                }
                var files = ExportNames.Count == 0 ? new Dictionary<int, string>() : FfmpegAlbumExporter.PlanNames(
                    ExportNames.Select(row => row.Number).ToArray(), ExportNames.ToDictionary(row => row.Number, row => row.FileName), extension,
                    UseFullWidthFileNameCharacters);
                var tracks = ExportNames.Select(row => files[row.Number] + "\n" + string.Join("\n",
                    FfmpegAlbumExporter.BuildTags(selections.Count == 0 ? null : selections, comparedCandidates, row.Number, ExportNames.Count, JapaneseGenres)
                        .Select(tag => $"    {tag.Key}  {tag.Value}")));
                return string.Join("\n\n", new[] { Path.Combine(OutputDirectory, folder) }.Concat(tracks));
            }
            catch (AlbumExportException ex) { return Text("ExportError" + ex.Error); }
        }
    }

    internal string SampleOutputPath(string album, string track, int formatIndex, string output, bool useFullWidthCharacters)
    {
        if (formatIndex == DesktopSettings.WavFormatIndex)
            return Path.Combine(output, "CDInfoWorks-…", "Track01.wav");
        try
        {
            var format = DesktopSettings.EncoderFormat(formatIndex) ?? AudioFormat.Flac;
            var number = Tracks.FirstOrDefault()?.Number ?? 1;
            var total = Math.Max(1, Tracks.Count);
            var selections = CurrentSelections();
            var folder = ExportNaming.AlbumPath(album, null, format, total, selections, JapaneseGenres, useFullWidthCharacters);
            return Path.Combine(output, folder, DesktopSettings.IsCueFormat(formatIndex) ? FfmpegAlbumExporter.ImageNames(folder, format).Audio :
                ExportNaming.TrackName(track, null, format, number, total, selections, JapaneseGenres, useFullWidthCharacters)
                    + FfmpegAlbumExporter.Format(format).Extension);
        }
        catch (AlbumExportException ex) { return Text("ExportError" + ex.Error); }
    }
    /// <summary>The folder the next rip goes to, as far as it is known now.</summary>
    public string RipDestination
    {
        get
        {
            if (string.IsNullOrWhiteSpace(OutputDirectory)) return Text("DestinationNotSet");
            if (Tracks.Count == 0) return OutputDirectory;
            if (IsWavSelected) return Path.Combine(OutputDirectory, "CDInfoWorks-…");
            // The album folder is named after values that are still to be chosen.
            if (HasMetadataConflicts) return Path.Combine(OutputDirectory, "…");
            try
            {
                return Path.Combine(OutputDirectory, ExportNaming.AlbumPath(AlbumTemplate, null, SelectedEncodingFormat ?? AudioFormat.Flac,
                    Tracks.Count, CurrentSelections(), JapaneseGenres, UseFullWidthFileNameCharacters));
            }
            catch (AlbumExportException) { return OutputDirectory; }
        }
    }
    public string RipDestinationLabel => Text("OutputDirectoryLabel");
    public string RipDestinationTip => RipDestination + "\n" + Text("DestinationTip");
    private void RefreshOutputPreview()
    {
        OnPropertyChanged(nameof(TagPreviewText));
        OnPropertyChanged(nameof(RipDestination));
        OnPropertyChanged(nameof(RipDestinationTip));
    }

    public string AlbumPathPreview
    {
        get
        {
            if (HasMetadataConflicts) return ConflictNotice;
            try { return Text("AlbumPathLabel") + "  " + ExportNaming.AlbumPath(AlbumTemplate, null, SelectedEncodingFormat ?? AudioFormat.Flac,
                toc?.Tracks.Length ?? 0, CurrentSelections(), JapaneseGenres, UseFullWidthFileNameCharacters); }
            catch (AlbumExportException) { return Text("ExportErrorInvalidTemplate"); }
        }
    }

    private AudioFormat? SelectedEncodingFormat => DesktopSettings.EncoderFormat(ExportFormatIndex);
    private bool FormatNeedsFfmpeg => SelectedEncodingFormat is { } format && format is not (AudioFormat.Wav or AudioFormat.WmaLossless);

    internal void ApplySettings(DesktopSettings settings)
    {
        var encoderChanged = UseLocalAppDataForFfmpeg != settings.UseLocalAppDataForFfmpeg ||
            !string.Equals(FfmpegPath, settings.FfmpegPath, StringComparison.OrdinalIgnoreCase);
        UseLocalAppDataForFfmpeg = settings.UseLocalAppDataForFfmpeg;
        FfmpegPath = settings.FfmpegPath;
        SkipFfmpegStartupPrompt = settings.SkipFfmpegStartupPrompt;
        CheckForUpdates = settings.CheckForUpdates;
        LastUpdateCheck = settings.LastUpdateCheck;
        SkippedUpdateVersion = settings.SkippedUpdateVersion;
        CdInfoMasterTermsAccepted = settings.CdInfoMasterTermsAccepted;
        CdInfoMasterTermsRequired = settings.CdInfoMasterTermsRequired;
        FreedbSubmitEmail = settings.FreedbSubmitEmail;
        if (encoderChanged) ShowEncoderSetupStatus(null);
        AlbumTemplate = settings.AlbumTemplate;
        TrackTemplate = settings.TrackTemplate;
        UseFullWidthFileNameCharacters = settings.UseFullWidthFileNameCharacters;
        ExportFormatIndex = settings.FormatIndex;
        IncludeCover = settings.IncludeCover;
        AutoVerify = settings.AutoVerify;
        SaveAlbumLogs = settings.SaveAlbumLogs;
        IndependentTest = settings.IndependentTest;
        EvictDriveCache = settings.EvictDriveCache;
        UseC2Pointers = settings.UseC2Pointers;
        AlignReadOverlaps = settings.AlignReadOverlaps;
        OverreadDiscEdges = settings.OverreadDiscEdges;
        DetectCueIndexes = settings.DetectCueIndexes;
        AutoLookupMusicBrainz = settings.AutoLookupMusicBrainz ?? settings.AutoLookup ?? true;
        AutoLookupFreedb = settings.AutoLookupFreedb ?? settings.AutoLookup ?? true;
        AutoLookupCdInfoMaster = settings.AutoLookupCdInfoMaster;
        AutoLookupPlayer = settings.AutoLookupPlayer;
        SourcePriority = settings.SourcePriority;
        CreditPriority = settings.CreditPriority;
        GenrePriority = settings.GenrePriority;
        SuggestionOrder = settings.SuggestionOrder;
        IgnoreVoiceCredit = settings.IgnoreVoiceCredit;
        VoiceCreditSaving = settings.VoiceCreditSaving;
        SuggestMetadata = settings.SuggestMetadata;
        PlayCompletionSound = settings.PlayCompletionSound;
        EjectAfterRip = settings.EjectAfterRip;
        LamePath = settings.LamePath;
        OutputDirectory = settings.OutputDirectory;
        encoding = settings.Encoding;
        Layout = settings.Layout;
        SetProperty(ref themeId, DesktopThemes.Normalize(settings.Theme), nameof(ThemeId));
        SetLanguage(settings.Language);
        RebuildMetadata();
    }

    private async Task<string?> GetOutputFolderAsync(string title, CancellationToken token)
    {
        if (Path.IsPathFullyQualified(OutputDirectory) && Directory.Exists(OutputDirectory)) return OutputDirectory;
        var folder = await selectFolder!(Text(title));
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(folder)) { SetStatus("StatusCancelled"); return null; }
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder)) { SetStatus("SettingsOutputInvalid"); return null; }
        OutputDirectory = folder;
        try { RememberOutputDirectory?.Invoke(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace("settings.output.error"); }
        return folder;
    }

    private bool CanOpenSavedFolder() => LastSavedFolder.Length > 0;
    partial void OnLastSavedFolderChanged(string value) => OpenSavedFolderCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanOpenSavedFolder))]
    private void OpenSavedFolder()
    {
        if (!Path.IsPathFullyQualified(LastSavedFolder) || !Directory.Exists(LastSavedFolder))
        { SetStatus("OpenSavedFolderError"); return; }
        try { using var process = Process.Start(new ProcessStartInfo(LastSavedFolder) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { SetStatus("OpenSavedFolderError"); }
    }

    partial void OnAlbumTemplateChanged(string value)
    {
        OnPropertyChanged(nameof(AlbumPathPreview));
        RefreshOutputPreview();
    }

    partial void OnOutputDirectoryChanged(string value) => RefreshOutputPreview();
    partial void OnTrackTemplateChanged(string value) => RefreshExportNames();
    partial void OnExportFormatIndexChanged(int value) => RefreshExportNames();

    [RelayCommand]
    private void ResetNames()
    {
        nameOverrides.Clear();
        RefreshExportNames();
    }

    private async Task<bool> LoadDriveDefaultsAsync(CdDrive drive, DiscToc disc, CancellationToken token)
    {
        if (findOffset is not null && string.IsNullOrWhiteSpace(ReadOffset))
        {
            var found = await findOffset(drive, token);
            token.ThrowIfCancellationRequested();
            if (found is int value)
            {
                ReadOffset = FormattableString.Invariant($"{value:+0;-0;0}");
                Trace("offset.auto");
            }
        }
        return await UpdatePlayerCandidateAsync(drive, disc, token);
    }

    private async Task<bool> UpdatePlayerCandidateAsync(CdDrive drive, DiscToc disc, CancellationToken token)
    {
        if (!AutoLookupPlayer) { SetPlayerLookup("AutoLookupSkipped"); return true; }
        if (readPlayerMetadata is null) { SetPlayerLookup("AutoLookupSkipped"); return true; }
        try
        {
            var match = await readPlayerMetadata(drive, disc, token);
            token.ThrowIfCancellationRequested();
            SetPlayerLookup(match is null ? "PlayerNoRecord" : "AutoLookupResults");
            var existing = Candidates.FirstOrDefault(item =>
                item.Candidate.Source.ProviderId is CdPlayerIni.ProviderId or PlayerDiscData.ProviderId);
            if (existing is not null && match is not null && existing.Candidate.Source.RecordId == match.Source.RecordId &&
                existing.Candidate.Source.SourceUri == match.Source.SourceUri && existing.Candidate.MatchKind == match.MatchKind &&
                existing.Candidate.Fields.Count == match.Fields.Count &&
                match.Fields.All(pair => existing.Candidate.Fields.GetValueOrDefault(pair.Key) == pair.Value)) return true;
            if (existing is not null)
            {
                Candidates.Remove(existing);
            }
            if (match is not null)
            {
                var row = new CandidateViewModel(match);
                row.SetEvidence(toc, culture);
                row.IsChecked = InitialCheck(row, singleRelease: true);
                Candidates.Add(row);
                Trace(match.Source.ProviderId == PlayerDiscData.ProviderId ? "player-discdata.matched" : "cdplayer-ini.matched");
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { Trace("player-metadata.error"); SetPlayerLookup("AutoLookupFailed"); return false; }
    }

    public async Task<bool> ReloadPlayerMetadataAsync()
    {
        if (!AutoLookupPlayer) return true;
        if (!CanRefresh() || IsPlaying) return false;
        if (SelectedDrive is not { } drive)
        {
            await RefreshDrivesCommand.ExecuteAsync(null);
            return true;
        }

        var loaded = false;
        await RunAsync(null, async token =>
        {
            DiscToc current;
            try { current = await drives!.ReadTocAsync(drive.Id, token); }
            catch (CdDriveException ex) when (ex.Error is CdDriveError.NoMedia or CdDriveError.NotReady or CdDriveError.DriveNotFound)
            {
                token.ThrowIfCancellationRequested();
                ClearDisc();
                SetStatus("DriveError" + ex.Error);
                loaded = true;
                return;
            }
            token.ThrowIfCancellationRequested();
            if (toc is not { } known || known.LeadOutLba != current.LeadOutLba || !known.Tracks.SequenceEqual(current.Tracks))
            {
                ClearDisc();
                loaded = await AcceptDiscTocAsync(drive, current, token);
                return;
            }
            loaded = await UpdatePlayerCandidateAsync(drive, current, token);
        });
        return loaded;
    }

    private void RefreshExportNames()
    {
        OnPropertyChanged(nameof(AlbumPathPreview));
        updatingNames = true;
        try
        {
            ExportNames.Clear();
            if (toc is null) return;
            var selections = CurrentSelections();
            foreach (var track in toc.Tracks)
            {
                var number = track.Number;
                var name = nameOverrides.TryGetValue(number, out var custom) ? custom : SuggestedName(number, toc.Tracks.Length, selections);
                var item = new ExportTrackName(number, name);
                item.PropertyChanged += (_, _) =>
                {
                    if (!updatingNames)
                    {
                        nameOverrides[number] = item.FileName;
                        RefreshOutputPreview();
                    }
                };
                ExportNames.Add(item);
            }
        }
        finally { updatingNames = false; RefreshOutputPreview(); }
    }

    private string SuggestedName(int track, int total, IReadOnlyDictionary<FieldKey, FieldSelection> selections)
    {
        try { return ExportNaming.TrackName(TrackTemplate, null, SelectedEncodingFormat ?? AudioFormat.Flac, track, total, selections,
            JapaneseGenres, UseFullWidthFileNameCharacters); }
        catch (AlbumExportException) { return FfmpegAlbumExporter.DefaultStem(track, null); }
    }

    private bool CanExport() => !IsBusy && lastRip?.Status == RipStatus.Completed && SelectedEncodingFormat is not null && !DesktopSettings.IsCueFormat(ExportFormatIndex) &&
        exporter is not null && selectFolder is not null;

    [RelayCommand(CanExecute = nameof(CanRip))]
    private Task StartRipAsync() => IsWavSelected ? RipWavAsync() :
        SaveExportAsync(toc!.Tracks.Select(track => track.Number).ToArray(), null, SelectedDrive);

    [RelayCommand(CanExecute = nameof(CanExport))]
    private Task ExportAsync() => SaveExportAsync(lastRip!.Tracks.Select(track => track.TrackNumber).ToArray(), lastRip, null);

    private Task SaveExportAsync(int[] tracks, RipResult? rip, CdDrive? drive)
    {
        var disc = toc!;
        var chosen = ChosenSelections();
        var selections = CurrentSelections();
        var spelling = SavedSpelling();
        var candidates = comparedCandidates.ToImmutableArray();
        var cueImage = DesktopSettings.IsCueFormat(ExportFormatIndex);
        var imported = drive is not null && !cueImage ? SelectedMusicCenterImport(candidates) : null;
        var conflicts = HasMetadataConflicts;
        var chosenCover = ChosenOutputCover;
        var names = tracks.ToDictionary(number => number, number =>
            nameOverrides.TryGetValue(number, out var custom) ? custom : SuggestedName(number, tracks.Length, selections));
        return RunAsync("StatusChooseExportFolder", async token =>
        {
            MusicCenterRecycleNotice = "";
            if (SelectedEncodingFormat is not { } format) { SetStatus("ErrorUnexpected"); return; }
            // Warn first, before other checks, the folder and reading the disc: this format cannot be saved without FFmpeg.
            if (FormatNeedsFfmpeg && string.IsNullOrWhiteSpace(FfmpegPath) &&
                AutomaticallyInstalledFfmpeg is null && RequireEncoder is { } require)
            {
                try { await require(UseLocalAppDataForFfmpeg, token); }
                catch (AlbumExportException ex) when (ex.Error is ExportError.FfmpegDownloadDeclined or ExportError.FfmpegDownloadFailed)
                {
                    SetStatus(ex.Error == ExportError.FfmpegDownloadDeclined ? "FfmpegRequiredCancelled" : "FfmpegAutoFailed");
                    ShowEncoderSetupStatus(ex.Error == ExportError.FfmpegDownloadDeclined ? "FfmpegDeclined" : null);
                    return;
                }
                ShowEncoderSetupStatus(null);
            }
            if (conflicts) { SetStatus("ConflictNotice"); return; }
            if (candidates.Any(candidate => candidate.Release?.TrackCount is int trackCount && trackCount != tracks.Length))
            {
                SetStatus("ErrorExportTrackCount");
                return;
            }
            int? offset = null;
            if (drive is not null && !string.IsNullOrWhiteSpace(ReadOffset))
            {
                if (!TryReadOffset(out var value)) { SetStatus("ErrorRipOffset"); return; }
                offset = value;
            }
            var saved = false;
            try
            {
                ExportNaming.AlbumPath(AlbumTemplate, null, format, tracks.Length, selections, JapaneseGenres, UseFullWidthFileNameCharacters);
                IReadOnlyDictionary<int, string> outputNames = new Dictionary<int, string>();
                if (!cueImage)
                {
                    ExportNaming.TrackName(TrackTemplate, null, format, tracks[0], tracks.Length, selections, JapaneseGenres,
                        UseFullWidthFileNameCharacters);
                    outputNames = FfmpegAlbumExporter.PlanNames(tracks, names, FfmpegAlbumExporter.Format(format).Extension,
                        UseFullWidthFileNameCharacters);
                }
                var folder = await GetOutputFolderAsync("StatusChooseExportFolder", token);
                if (folder is null) return;

                var metadata = selections.Count == 0 ? null :
                    new MetadataConfirmationService(TimeProvider.System).Confirm(new(candidates, chosen), true).WithSavedSpelling(spelling);
                var request = new AlbumExportOptions(metadata, format, folder, names, FfmpegPath, IncludeCover)
                    { AlbumTemplate = AlbumTemplate, ChosenCover = chosenCover, Encoding = encoding, SourceToc = disc, AutoVerify = AutoVerify,
                        LamePath = LamePath, SaveAlbumLogs = SaveAlbumLogs, JapaneseGenres = JapaneseGenres,
                        UseLocalAppDataForFfmpeg = UseLocalAppDataForFfmpeg, UseFullWidthFileNameCharacters = UseFullWidthFileNameCharacters,
                        ProvideFfmpeg = RequireEncoder };
                AlbumExportResult result;
                if (drive is null)
                {
                    SetStatus("StatusEncoding");
                    result = await exporter!.ExportAsync(request, rip!, token, TrackProgress(disc, "StatusEncoding", false, token));
                }
                else
                {
                    SetStatus("StatusPreparingEncoder");
                    var settings = CreateReadSettings(offset);
                    var ripRequest = new RipRequest(drive.Id, disc, [.. tracks], settings, folder)
                    { DriveName = drive.DisplayName, IndependentTest = IndependentTest, AutoVerify = AutoVerify };
                    var stage = cueImage && format == AudioFormat.Wav ? "StatusRipping" : "StatusPreparingEncoder";
                    var progress = TrackProgress(disc, stage, ripRequest.IndependentTest, token);
                    var direct = cueImage
                        ? await exporter!.ExportImageAsync(request, directRipper!, ripRequest, progress, token)
                        : await exporter!.ExportDirectAsync(request, directRipper!, ripRequest, progress, token);
                    result = direct.Export;
                    directVerification = direct.Checksums.Count > 0 ? direct.Checksums : null;
                    directOffsetKnown = offset is not null;
                    preferDirectVerification = true;
                }
                if (drive is null) preferDirectVerification = false;
                ShowEncoderSetupStatus(null);
                ClearVerification();
                UseQualityLog(result.QualityLogPath, result.IndependentResults);
                EncodedFolder = result.Folder;
                MarkSavedTracks(tracks, result.Folder);
                SavedFolderNote = string.Join(" ", new[]
                {
                    result.NumberedFolder ? Text("NumberedFolder") : "",
                    result.TagWarnings.IsDefaultOrEmpty ? "" : FormatText("TagFieldsSkipped", SkippedTagFieldNames(result.TagWarnings))
                }.Where(note => note.Length > 0));
                saved = true;
                SetStatus(result.CoverEmbedded ? "StatusEncodedCover" : result.CoverUnavailable ? "StatusEncodedCoverMissing" : "StatusEncoded",
                    showDirectOffsetMessage: HasAccurateRip && drive is not null && directVerification is null && !AutoVerify);
                EndRipProgress();
                await VerifyAfterSaveAsync(disc, rip, drive is null ? null : directVerification, token);
                if (drive is not null) await NotifyRipCompletedAsync(drive, disc, token);
                if (imported is not null)
                    await OfferMusicCenterRecycleAsync(imported, tracks.Select(number => Path.Combine(result.Folder, outputNames[number])).ToArray(), token);
            }
            catch (AlbumExportException ex)
            {
                ShowFailureLog(ex);
                SetStatus(ex.Error switch
                {
                    ExportError.FfmpegDownloadFailed => "FfmpegAutoFailed",
                    ExportError.FfmpegDownloadDeclined => "FfmpegRequiredCancelled",
                    _ => "ExportError" + ex.Error
                });
                if (ex.Error == ExportError.FfmpegDownloadFailed) ShowEncoderSetupStatus(null);
            }
            catch (Exception ex) when (ex is not CdDriveException && ex is (IOException or InvalidDataException or UnauthorizedAccessException))
            { ShowFailureLog(ex); SetStatus("ExportErrorEncodeFailed"); }
            finally { EndRipProgress(); if (!saved) ClearTrackCompletion(); }
        }, stopPlayback: drive is not null);
    }
}

public sealed partial class MainWindowViewModel
{
    private string SkippedTagFieldNames(IEnumerable<ExportTagWarning> warnings) =>
        string.Join(Text("ListSeparator"), warnings.Select(warning => warning.Field).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(field => Enum.TryParse<AudioTagField>(field, out var known) ? Text("TagField" + known) : field));
}

public sealed partial class ExportTrackName(int number, string name) : ObservableObject
{
    public int Number { get; } = number;
    [ObservableProperty] private string fileName = name;
}
