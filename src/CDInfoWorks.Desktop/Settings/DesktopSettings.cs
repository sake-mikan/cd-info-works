using System.Text.Json;
using CDInfoWorks.Domain.Encoding;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Exporting;

namespace CDInfoWorks.Desktop.Settings;

internal sealed record DesktopSettings
{
    // The original per-track output formats retain their settings.json indexes.
    public const int WavFormatIndex = (int)AudioFormat.Wav;
    public const int CueWavFormatIndex = (int)AudioFormat.Wma + 1;
    public const int CueFlacFormatIndex = CueWavFormatIndex + 1;
    public const int RecommendedFieldPriority = 7;
    public static bool IsValidFormatIndex(int index) => index is >= 0 and <= (int)AudioFormat.WmaLossless;
    public static bool IsCueFormat(int index) => index is CueWavFormatIndex or CueFlacFormatIndex;
    public static AudioFormat? EncoderFormat(int index) => index switch
    {
        CueWavFormatIndex => AudioFormat.Wav,
        CueFlacFormatIndex => AudioFormat.Flac,
        WavFormatIndex => null,
        _ when Enum.IsDefined((AudioFormat)index) => (AudioFormat)index,
        _ => null
    };

    public string FfmpegPath { get; init; } = DesktopPaths.EnvironmentValue("FFMPEG") ?? "";
    public bool UseLocalAppDataForFfmpeg { get; init; }
    /// <summary>Set by "Don't show this again" in the startup FFmpeg prompt. Saving still asks before downloading.</summary>
    public bool SkipFfmpegStartupPrompt { get; init; }
    /// <summary>Checks GitHub for a newer release at startup, at most once a day.</summary>
    public bool CheckForUpdates { get; init; } = true;
    public DateTimeOffset? LastUpdateCheck { get; init; }
    /// <summary>Set by "Skip this version". The startup check then stays quiet until a newer release.</summary>
    public string? SkippedUpdateVersion { get; init; }
    /// <summary>The CD Info Master submission terms version the user agreed to.</summary>
    public string? CdInfoMasterTermsAccepted { get; init; }
    /// <summary>A newer terms version CD Info Master asked for; this build cannot submit under it.</summary>
    public string? CdInfoMasterTermsRequired { get; init; }
    /// <summary>The address sent with freedb 日本語 submissions. Kept on this PC only.</summary>
    public string? FreedbSubmitEmail { get; init; }
    public string AlbumTemplate { get; init; } = ExportNaming.DefaultFolder;
    public string TrackTemplate { get; init; } = ExportNaming.DefaultTrack;
    public bool UseFullWidthFileNameCharacters { get; init; }
    public int FormatIndex { get; init; }
    public bool IncludeCover { get; init; } = true;
    public bool AutoVerify { get; init; } = true;
    public bool SaveAlbumLogs { get; init; }
    public bool IndependentTest { get; init; }
    public bool EvictDriveCache { get; init; }
    public bool UseC2Pointers { get; init; }
    public bool AlignReadOverlaps { get; init; }
    public bool OverreadDiscEdges { get; init; }
    public bool DetectCueIndexes { get; init; }
    public bool? AutoLookup { get; init; } // Legacy shared preference.
    public bool? AutoLookupMusicBrainz { get; init; }
    public bool? AutoLookupFreedb { get; init; }
    public bool AutoLookupCdInfoMaster { get; init; } = true;
    public bool AutoLookupPlayer { get; init; } = true;
    public bool SuggestMetadata { get; init; } = true;
    public int SourcePriority { get; init; }
    public int CreditPriority { get; init; } = RecommendedFieldPriority;
    public int GenrePriority { get; init; } = RecommendedFieldPriority;
    public int SuggestionOrder { get; init; }
    /// <summary>Compares "Character (CV.Actor)" and "Character (Actor)" as the same artist.</summary>
    public bool IgnoreVoiceCredit { get; init; } = true;
    public VoiceCreditSaving VoiceCreditSaving { get; init; } = VoiceCreditSaving.Remove;
    public string? Language { get; init; }
    public string Theme { get; init; } = DesktopThemes.ClassicBlue;
    public bool PlayCompletionSound { get; init; }
    public bool EjectAfterRip { get; init; }
    public string LamePath { get; init; } = "";
    public string OutputDirectory { get; init; } = "";
    public AudioEncodingOptions Encoding { get; init; } = AudioEncodingOptions.Default;
    public WindowLayout? Layout { get; init; }
}

internal sealed class DesktopSettingsStore(string path)
{
    public static DesktopSettingsStore ForCurrentUser() =>
        new(Path.Combine(DesktopPaths.UserRoot, "settings.json"));

    public DesktopSettings Load()
    {
        try
        {
            using var input = File.OpenRead(path);
            if (input.Length <= 64 * 1024 && JsonSerializer.Deserialize<DesktopSettings>(input) is { } settings)
                return settings with
                {
                    FfmpegPath = settings.FfmpegPath ?? "", LamePath = settings.LamePath ?? "",
                    AlbumTemplate = settings.AlbumTemplate ?? ExportNaming.DefaultFolder,
                    TrackTemplate = settings.TrackTemplate ?? ExportNaming.DefaultTrack,
                    OutputDirectory = settings.OutputDirectory ?? "",
                    FormatIndex = DesktopSettings.IsValidFormatIndex(settings.FormatIndex) ? settings.FormatIndex : 0,
                    SourcePriority = Math.Clamp(settings.SourcePriority, 0, 5),
                    CreditPriority = Math.Clamp(settings.CreditPriority, 0, DesktopSettings.RecommendedFieldPriority),
                    GenrePriority = Math.Clamp(settings.GenrePriority, 0, DesktopSettings.RecommendedFieldPriority),
                    SuggestionOrder = Math.Clamp(settings.SuggestionOrder, 0, 2),
                    VoiceCreditSaving = Enum.IsDefined(settings.VoiceCreditSaving) ? settings.VoiceCreditSaving : VoiceCreditSaving.Remove,
                    Encoding = settings.Encoding?.IsValid() == true ? settings.Encoding : AudioEncodingOptions.Default
                };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    public void RememberOutputDirectory(string directory) => Save(Load() with { OutputDirectory = directory });

    public void Save(DesktopSettings settings)
    {
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        var temporary = Path.Combine(folder, $".settings-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew))
                JsonSerializer.Serialize(output, settings);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
