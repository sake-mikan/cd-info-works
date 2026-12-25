using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Diagnostics;
using System.ComponentModel;
using CDInfoWorks.Desktop.Settings;
using CDInfoWorks.Desktop.Localization;
using CDInfoWorks.Domain.Encoding;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Exporting;

namespace CDInfoWorks.Desktop.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly MainWindowViewModel main;
    private readonly DesktopSettingsStore store;
    private string? automaticFfmpegPath;

    internal SettingsViewModel(MainWindowViewModel main, DesktopSettingsStore store)
    {
        this.main = main;
        this.store = store;
        useLocalAppDataForFfmpeg = main.UseLocalAppDataForFfmpeg;
        automaticFfmpegPath = main.AutomaticallyInstalledFfmpeg;
        ffmpegPath = string.IsNullOrWhiteSpace(main.FfmpegPath) ? automaticFfmpegPath ?? "" : main.FfmpegPath;
        albumTemplate = main.AlbumTemplate;
        trackTemplate = main.TrackTemplate;
        useFullWidthFileNameCharacters = main.UseFullWidthFileNameCharacters;
        formatIndex = main.ExportFormatIndex;
        includeCover = main.IncludeCover;
        autoVerify = main.AutoVerify;
        saveAlbumLogs = main.SaveAlbumLogs;
        independentTest = main.IndependentTest;
        readOffset = main.ReadOffset;
        swapSampleBytes = main.SwapSampleBytes;
        evictDriveCache = main.EvictDriveCache;
        useC2Pointers = main.UseC2Pointers;
        alignReadOverlaps = main.AlignReadOverlaps;
        overreadDiscEdges = main.OverreadDiscEdges;
        detectCueIndexes = main.DetectCueIndexes;
        autoLookupMusicBrainz = main.AutoLookupMusicBrainz;
        autoLookupFreedb = main.AutoLookupFreedb;
        autoLookupCdInfoMaster = main.AutoLookupCdInfoMaster;
        autoLookupPlayer = main.AutoLookupPlayer;
        suggestMetadata = main.SuggestMetadata;
        sourcePriority = main.SourcePriority;
        creditPriority = main.CreditPriority;
        genrePriority = main.GenrePriority;
        suggestionOrder = main.SuggestionOrder;
        ignoreVoiceCredit = main.IgnoreVoiceCredit;
        voiceCreditSavingIndex = (int)main.VoiceCreditSaving;
        selectedLanguage = Languages.First(language => language.Code == main.Language);
        Themes = DesktopThemes.Options.Select(theme => new ThemeOption(theme.Id, main.Text(theme.LabelKey))).ToArray();
        selectedTheme = Themes.First(theme => theme.Id == main.ThemeId);
        playCompletionSound = main.PlayCompletionSound;
        ejectAfterRip = main.EjectAfterRip;
        checkForUpdates = main.CheckForUpdates;
        lamePath = main.LamePath;
        outputDirectory = main.OutputDirectory;
        var options = main.EncodingOptions;
        mp3Vbr = options.Mp3Vbr;
        mp3Bitrate = options.Mp3Bitrate;
        mp3Quality = options.Mp3Quality;
        aacVbr = options.AacVbr;
        aacBitrate = options.AacBitrate;
        wmaBitrate = options.WmaBitrate;
        aacQuality = options.AacQuality;
        flacCompression = options.FlacCompression;
    }

    [ObservableProperty] private bool ignoreVoiceCredit;
    [ObservableProperty] private int voiceCreditSavingIndex;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FfmpegStatus))] private string ffmpegPath;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FfmpegDownloadDestination))] private bool useLocalAppDataForFfmpeg;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SampleOutputPath), nameof(PreviewFolder), nameof(PreviewFile), nameof(TemplateWarning))]
    private string albumTemplate;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SampleOutputPath), nameof(PreviewFolder), nameof(PreviewFile), nameof(TemplateWarning))]
    private string trackTemplate;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SampleOutputPath), nameof(PreviewFolder), nameof(PreviewFile),
        nameof(TemplateWarning), nameof(TemplateHint))]
    private bool useFullWidthFileNameCharacters;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowMp3Settings), nameof(ShowAacSettings), nameof(ShowFlacSettings), nameof(ShowWmaSettings),
        nameof(ShowWmaLosslessSettings), nameof(SampleOutputPath),
        nameof(PreviewFolder), nameof(PreviewFile), nameof(TemplateWarning))]
    private int formatIndex;
    [ObservableProperty] private bool includeCover;
    [ObservableProperty] private bool autoVerify;
    [ObservableProperty] private bool saveAlbumLogs;
    [ObservableProperty] private bool independentTest;
    [ObservableProperty] private string readOffset;
    [ObservableProperty] private bool swapSampleBytes;
    [ObservableProperty] private bool evictDriveCache;
    [ObservableProperty] private bool useC2Pointers;
    [ObservableProperty] private bool alignReadOverlaps;
    [ObservableProperty] private bool overreadDiscEdges;
    [ObservableProperty] private bool detectCueIndexes;
    [ObservableProperty] private bool autoLookupMusicBrainz;
    [ObservableProperty] private bool autoLookupFreedb;
    [ObservableProperty] private bool autoLookupCdInfoMaster;
    [ObservableProperty] private bool autoLookupPlayer;
    [ObservableProperty] private bool suggestMetadata;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PriorityRows))] private int sourcePriority;
    [ObservableProperty] private int creditPriority;
    [ObservableProperty] private int genrePriority;
    [ObservableProperty] private int suggestionOrder;
    [ObservableProperty] private UiLanguage? selectedLanguage;
    [ObservableProperty] private bool playCompletionSound;
    [ObservableProperty] private bool checkForUpdates;
    [ObservableProperty] private bool ejectAfterRip;
    [ObservableProperty] private ThemeOption? selectedTheme;
    public IReadOnlyList<ThemeOption> Themes { get; }
    public string ThemeLabel => main.Text("ThemeLabel");
    public string ResetSettingsLabel => main.Text("ResetSettingsLabel");
    [ObservableProperty, NotifyPropertyChangedFor(nameof(LameStatus))] private string lamePath;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SampleOutputPath), nameof(PreviewFolder), nameof(PreviewFile), nameof(TemplateWarning))]
    private string outputDirectory;
    [ObservableProperty] private string error = "";
    [ObservableProperty] private bool mp3Vbr;
    [ObservableProperty] private int mp3Bitrate;
    [ObservableProperty] private int mp3Quality;
    [ObservableProperty] private bool aacVbr;
    [ObservableProperty] private int aacBitrate;
    [ObservableProperty] private int wmaBitrate;
    [ObservableProperty] private int aacQuality;
    [ObservableProperty] private int flacCompression;

    public string Title => main.SettingsLabel;
    public string CdReadingTabLabel => main.Text("CdReadingTab");
    public string SelectedDriveLabel => main.SelectedDrive?.DisplayName ?? main.Text("StatusChooseDrive");
    public string OffsetLabel => main.Text("OffsetLabel");
    public string ByteSwapLabel => main.Text("ByteSwapLabel");
    public bool HasAccurateRip => main.HasAccurateRip;
    public string OffsetSettingsHint => main.Text(HasAccurateRip ? "OffsetSettingsHint" : "ManualOffsetSettingsHint");
    public string FfmpegHint => main.FfmpegHint;
    public string AlbumTemplateLabel => main.AlbumTemplateLabel;
    public string TrackTemplateLabel => main.TrackTemplateLabel;
    public string NamingTokensLabel => main.NamingTokensLabel;
    public string NamePreviewLabel => main.Text(main.Tracks.Count > 0 ? "NamePreviewDisc" : "NamePreviewSample");
    public string VerifyGroupLabel => main.Text("VerifyGroupLabel");
    public string CompletionGroupLabel => main.Text("CompletionGroupLabel");
    public string SuggestedModeLabel => main.Text("SuggestedModeLabel");
    public string SourcePriorityLabel => main.Text("SourcePriorityLabel");
    public string CreditPriorityLabel => main.Text("CreditPriorityLabel");
    public string GenrePriorityLabel => main.Text("GenrePriorityLabel");
    private static readonly string[] ProviderNames = ["MusicBrainz", "Player", "freedb 日本語"];
    public IReadOnlyList<string> Priorities { get; } = MainWindowViewModel.SourceOrders.Select(order =>
        string.Join(" → ", order.Select(index => ProviderNames[index]))).ToArray();
    public IReadOnlyList<string> FieldPriorities => [main.Text("UseCommonPriority"), .. Priorities, main.Text("UseRecommendedPriority")];
    public IReadOnlyList<string> AlbumTokens { get; } = ["{album}", "{albumartist}", "{disc:00}", "{totaldiscs}", "{year}", "{date}", "{genre}",
        "{catalog}", "{barcode}", "{format}"];
    public IReadOnlyList<string> TrackTokens { get; } = ["{track:00}", "{title}", "{artist}", "{album}", "{albumartist}", "{totaltracks}",
        "{disc:00}", "{year}", "{genre}", "{catalog}", "{format}"];
    public string SampleOutputPath => main.SampleOutputPath(AlbumTemplate, TrackTemplate, FormatIndex, OutputDirectory.Trim(),
        UseFullWidthFileNameCharacters);
    private bool CanPreviewPath => FormatIndex == DesktopSettings.WavFormatIndex || !main.HasMetadataConflicts;
    public string PreviewFolder => CanPreviewPath && ValidateTemplates() ? Path.GetDirectoryName(SampleOutputPath) ?? "" : "";
    public string PreviewFile => CanPreviewPath && ValidateTemplates() ? Path.GetFileName(SampleOutputPath) : "";
    public string TemplateWarning => !ValidateTemplates() ? main.Text("KnownTemplateError") :
        !CanPreviewPath ? main.ConflictNotice : SampleOutputPath.Length >= 240 ? main.Text("NameLongPath") : "";
    public string TemplateHint => main.Text(UseFullWidthFileNameCharacters ? "NameFullWidthHint" : "NameTemplateHint");
    public string FullWidthFileNameLabel => main.Text("NameFullWidthLabel");
    public string InsertTokenHint => main.Text("InsertTokenHint");
    public string EncoderFormatHint => main.Text("EncoderFormatHint");
    public string SourcesHeading => main.Text("MetadataSourcesHeading");
    public string SuggestedHeading => main.Text("SuggestedHeading");
    public string CddbLabel => main.Text("CddbSettings");
    public string SavePathsLabel => main.Text("SavePathsSettings");
    public string WmaLosslessHint => main.Text("WmaLosslessHint");
    public string PlayerStatus => main.PlayerLocation?.Invoke() is { } path ? main.Text("PlayerDataFound") + " · " + path : main.Text("PlayerDataMissing");
    public string FfmpegStatus => EncoderStatus(FfmpegPath, "ffmpeg.exe");
    public string LameStatus => EncoderStatus(LamePath, "lame.exe", "lame_enc.dll");
    public string AutoEncoderLabel => main.Text("EncoderAuto");
    public bool CanAutoEncoder => main.ProvisionEncoder is not null;
    public string FfmpegDownloadLocationLabel => main.Text("FfmpegDownloadLocation");
    public string FfmpegLocalAppDataLabel => main.Text("FfmpegLocalAppData");
    public string FfmpegDownloadDestination => main.FfmpegDownloadPath(UseLocalAppDataForFfmpeg) ?? "";
    public string ManageChoicesLabel => main.Text("ManageChoices");
    public IReadOnlyList<string> SuggestionOrders => [main.Text("SuggestionsVote"), main.Text("SuggestionsPriority"), main.Text("SuggestionsCoverage")];
    public string VoiceCreditHeading => main.Text("VoiceCreditHeading");
    public string VoiceCreditIgnoreLabel => main.Text("VoiceCreditIgnoreLabel");
    public string VoiceCreditSavingLabel => main.Text("VoiceCreditSavingLabel");
    public string VoiceCreditHint => main.Text("VoiceCreditHint");
    public IReadOnlyList<string> VoiceCreditSavings => [main.Text("VoiceCreditSavingKeep"), main.Text("VoiceCreditSavingAdd"), main.Text("VoiceCreditSavingRemove")];
    public string SelectionPolicyHelp => main.Text("SelectionPolicyHelp");
    public string ArtistAlbumPreset => main.Text("ArtistAlbumPreset");
    public string YearAlbumPreset => main.Text("YearAlbumPreset");

    internal MainWindowViewModel Main => main;

    [RelayCommand]
    private async Task UseAutoEncoderAsync(CancellationToken token)
    {
        if (main.ProvisionEncoder is not { } provision) return;
        try
        {
            Error = main.Text("FfmpegPreparing");
            // No timeout here: the user is first asked whether to download, and the download has its own deadline.
            automaticFfmpegPath = await provision(UseLocalAppDataForFfmpeg, token);
            FfmpegPath = automaticFfmpegPath;
            main.ShowEncoderSetupStatus(null);
            Error = "";
        }
        catch (AlbumExportException ex) when (ex.Error == ExportError.FfmpegDownloadDeclined) { Error = ""; }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException or UnauthorizedAccessException)
        { Error = main.Text("FfmpegAutoFailed"); }
    }

    private string EncoderStatus(string path, params string[] names)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path) || !names.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
            return main.Text("EncoderMissing");
        try
        {
            var version = FileVersionInfo.GetVersionInfo(path).ProductVersion;
            return main.Text("EncoderFound") + (string.IsNullOrWhiteSpace(version) ? "" : $" · {version}");
        }
        catch (IOException) { return main.Text("EncoderFound"); }
    }

    private bool ValidateTemplates()
    {
        try
        {
            var format = DesktopSettings.EncoderFormat(FormatIndex) ?? AudioFormat.Flac;
            if (!Enum.IsDefined(format)) return false;
            ExportNaming.AlbumPath(AlbumTemplate, null, format, 1, useFullWidthCharacters: UseFullWidthFileNameCharacters);
            ExportNaming.TrackName(TrackTemplate, null, format, 1, 1, useFullWidthCharacters: UseFullWidthFileNameCharacters);
            return true;
        }
        catch (AlbumExportException) { return false; }
    }
    public string CoverLabel => main.CoverLabel;
    public string AutoVerifyLabel => main.Text("AutoVerifyLabel");
    public string SaveAlbumLogsLabel => main.Text("SaveAlbumLogsLabel");
    public string IndependentTestLabel => main.Text("IndependentTestLabel");
    public string CdReadingLabel => main.Text("CdReadingLabel");
    public string CacheEvictionLabel => main.Text("CacheEvictionLabel");
    public string C2PointersLabel => main.Text("C2PointersLabel");
    public string AlignReadsLabel => main.Text("AlignReadsLabel");
    public string OverreadLabel => main.Text("OverreadLabel");
    public string CueIndexesLabel => main.Text("CueIndexesLabel");
    public string DriveReadOptionsHint => main.Text("DriveReadOptionsHint");
    public string MusicBrainzAutoLabel => main.Text("MusicBrainzAutoLabel");
    public string FreedbAutoLabel => main.Text("FreedbAutoLabel");
    public string CdInfoMasterAutoLabel => main.Text("CdInfoMasterAuto");
    public string PlayerAutoLabel => main.Text("PlayerAutoLabel");
    public string DragPrioritiesHint => main.Text("DragPrioritiesHint");
    public IReadOnlyList<SourcePriorityRow> PriorityRows => MainWindowViewModel.SourceOrders[Math.Clamp(SourcePriority, 0, 5)]
        .Select((provider, position) => new SourcePriorityRow(position, $"{position + 1}. {ProviderNames[provider]}")).ToArray();

    internal void MovePriority(int from, int to)
    {
        if (from == to) return;
        var order = MainWindowViewModel.SourceOrders[SourcePriority].ToList();
        var item = order[from];
        order.RemoveAt(from);
        order.Insert(to, item);
        SourcePriority = Array.FindIndex(MainWindowViewModel.SourceOrders, candidate => candidate.SequenceEqual(order));
    }
    public string GeneralLabel => main.Text("GeneralSettingsLabel");
    public string EncoderLabel => main.EncoderSettingsLabel;
    public string LanguageSettingLabel => main.Text("LanguageSettingLabel");
    public IReadOnlyList<UiLanguage> Languages => UiStrings.Languages;
    public string SoundLabel => main.Text("SoundLabel");
    public string EjectLabel => main.Text("EjectLabel");
    public string UpdateCheckLabel => main.Text("UpdateCheckSetting");
    public string LameHint => main.Text("LamePathHint");
    public string BrowseEncoderLabel => main.Text("BrowseEncoderLabel");
    public string OutputDirectoryLabel => main.Text("OutputDirectoryLabel");
    public string OutputDirectoryHint => main.Text("OutputDirectoryHint");
    public string BrowseOutputLabel => main.Text("BrowseOutputLabel");
    public string SaveLabel => main.Text("SettingsSaveLabel");
    public string CancelLabel => main.CancelLabel;
    public string FormatLabel => main.Text("SettingsFormatLabel");
    public IReadOnlyList<string> Formats => main.ExportFormats;
    public bool ShowMp3Settings => FormatIndex == (int)AudioFormat.LameMp3;
    public bool ShowAacSettings => FormatIndex == (int)AudioFormat.Aac;
    public bool ShowFlacSettings => DesktopSettings.EncoderFormat(FormatIndex) == AudioFormat.Flac;
    public bool ShowWmaSettings => FormatIndex == (int)AudioFormat.Wma;
    public bool ShowWmaLosslessSettings => FormatIndex == (int)AudioFormat.WmaLossless;
    public IReadOnlyList<int> Bitrates => AudioEncodingOptions.Bitrates;
    public IReadOnlyList<int> Mp3Levels { get; } = Enumerable.Range(0, 10).ToArray();
    public IReadOnlyList<int> AacLevels { get; } = Enumerable.Range(1, 5).ToArray();
    public IReadOnlyList<int> FlacLevels { get; } = Enumerable.Range(0, 13).ToArray();
    public string BitrateLabel => main.Text("BitrateLabel");
    public string VbrLabel => main.Text("VbrLabel");
    public string Mp3QualityLabel => main.Text("Mp3QualityLabel");
    public string AacQualityLabel => main.Text("AacQualityLabel");
    public string FlacCompressionLabel => main.Text("FlacCompressionLabel");
    public string FlacCompressionHint => main.Text("FlacCompressionHint");

    internal void UpdateAutomaticFfmpegPath(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.AutomaticallyInstalledFfmpeg)) RefreshAutomaticFfmpegPath();
    }

    partial void OnUseLocalAppDataForFfmpegChanged(bool value) => RefreshAutomaticFfmpegPath();

    private void RefreshAutomaticFfmpegPath()
    {
        var path = main.FindAutomaticFfmpeg(UseLocalAppDataForFfmpeg);
        if (string.IsNullOrWhiteSpace(FfmpegPath) || string.Equals(FfmpegPath, automaticFfmpegPath, StringComparison.OrdinalIgnoreCase))
            FfmpegPath = path ?? "";
        automaticFfmpegPath = path;
    }

    internal bool TrySave()
    {
        var offset = ReadOffset.Trim();
        if (offset.Length > 0 && !MainWindowViewModel.TryParseReadOffset(offset, out _))
        {
            Error = main.Text("ErrorRipOffset");
            return false;
        }
        if (!DesktopSettings.IsValidFormatIndex(FormatIndex)) return false;
        var lame = LamePath.Trim();
        if (lame.Length > 0 && (!Path.IsPathFullyQualified(lame) || !File.Exists(lame) ||
            !new[] { "lame.exe", "lame_enc.dll" }.Contains(Path.GetFileName(lame), StringComparer.OrdinalIgnoreCase)))
        { Error = main.Text("ExportErrorExternalLame"); return false; }
        var root = OutputDirectory.Trim();
        if (root.Length > 0 && (!Path.IsPathFullyQualified(root) || !Directory.Exists(root)))
        { Error = main.Text("SettingsOutputInvalid"); return false; }
        var encoding = new AudioEncodingOptions
        {
            Mp3Vbr = Mp3Vbr, Mp3Bitrate = Mp3Bitrate, Mp3Quality = Mp3Quality,
            AacVbr = AacVbr, AacBitrate = AacBitrate, AacQuality = AacQuality, FlacCompression = FlacCompression, WmaBitrate = WmaBitrate
        };
        if (!encoding.IsValid()) { Error = main.Text("ExportErrorInvalidEncoding"); return false; }
        try
        {
            var format = DesktopSettings.EncoderFormat(FormatIndex) ?? AudioFormat.Flac;
            ExportNaming.AlbumPath(AlbumTemplate, null, format, 1, useFullWidthCharacters: UseFullWidthFileNameCharacters);
            ExportNaming.TrackName(TrackTemplate, null, format, 1, 1, useFullWidthCharacters: UseFullWidthFileNameCharacters);
        }
        catch (AlbumExportException ex) { Error = main.Text("ExportError" + ex.Error); return false; }
        var selectedFfmpeg = FfmpegPath.Trim();
        if (string.Equals(selectedFfmpeg, automaticFfmpegPath, StringComparison.OrdinalIgnoreCase))
            selectedFfmpeg = "";
        var settings = new DesktopSettings
        {
            FfmpegPath = selectedFfmpeg, UseLocalAppDataForFfmpeg = UseLocalAppDataForFfmpeg,
            SkipFfmpegStartupPrompt = main.SkipFfmpegStartupPrompt,
            CheckForUpdates = CheckForUpdates, LastUpdateCheck = main.LastUpdateCheck, SkippedUpdateVersion = main.SkippedUpdateVersion,
            CdInfoMasterTermsAccepted = main.CdInfoMasterTermsAccepted,
            CdInfoMasterTermsRequired = main.CdInfoMasterTermsRequired,
            FreedbSubmitEmail = main.FreedbSubmitEmail,
            AlbumTemplate = AlbumTemplate, TrackTemplate = TrackTemplate,
            UseFullWidthFileNameCharacters = UseFullWidthFileNameCharacters,
            FormatIndex = FormatIndex, IncludeCover = IncludeCover, AutoVerify = AutoVerify, SaveAlbumLogs = SaveAlbumLogs,
            AutoLookupMusicBrainz = AutoLookupMusicBrainz, AutoLookupFreedb = AutoLookupFreedb, AutoLookupPlayer = AutoLookupPlayer,
            AutoLookupCdInfoMaster = AutoLookupCdInfoMaster,
            SuggestMetadata = SuggestMetadata, SourcePriority = Math.Clamp(SourcePriority, 0, 5),
            CreditPriority = Math.Clamp(CreditPriority, 0, DesktopSettings.RecommendedFieldPriority),
            GenrePriority = Math.Clamp(GenrePriority, 0, DesktopSettings.RecommendedFieldPriority),
            SuggestionOrder = Math.Clamp(SuggestionOrder, 0, 2),
            IgnoreVoiceCredit = IgnoreVoiceCredit, VoiceCreditSaving = (VoiceCreditSaving)Math.Clamp(VoiceCreditSavingIndex, 0, 2),
            Language = SelectedLanguage?.Code ?? main.Language, Theme = SelectedTheme?.Id ?? main.ThemeId, LamePath = lame,
            PlayCompletionSound = PlayCompletionSound, EjectAfterRip = EjectAfterRip,
            OutputDirectory = root, Encoding = encoding, IndependentTest = IndependentTest,
            EvictDriveCache = EvictDriveCache, UseC2Pointers = UseC2Pointers, AlignReadOverlaps = AlignReadOverlaps,
            OverreadDiscEdges = OverreadDiscEdges, DetectCueIndexes = DetectCueIndexes, Layout = main.Layout
        };
        return SaveAndApply(settings, offset, SwapSampleBytes);
    }

    internal bool TryReset() => SaveAndApply(new DesktopSettings(), "", false);

    private bool SaveAndApply(DesktopSettings settings, string offset, bool swapBytes)
    {
        try { store.Save(settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Error = main.Text("SettingsSaveError"); return false; }
        main.ApplySettings(settings);
        main.ReadOffset = offset;
        main.SwapSampleBytes = swapBytes;
        return true;
    }
}

public sealed record SourcePriorityRow(int Position, string Display);
public sealed record ThemeOption(string Id, string Name);
