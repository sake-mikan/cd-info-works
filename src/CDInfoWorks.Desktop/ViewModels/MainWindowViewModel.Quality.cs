using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CDInfoWorks.Domain.Ripping;
using CDInfoWorks.Infrastructure.Ripping;

namespace CDInfoWorks.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private string? verificationLogPath;
    private IReadOnlyList<IndependentTrackResult> independentResults = [];
    private bool directOffsetKnown;
    [ObservableProperty] private bool independentTest;
    internal bool EvictDriveCache { get; private set; }
    internal bool UseC2Pointers { get; private set; }
    internal bool AlignReadOverlaps { get; private set; }
    internal bool OverreadDiscEdges { get; private set; }
    internal bool DetectCueIndexes { get; private set; }

    private DriveReadSettings CreateReadSettings(int? offset) => new(offset, UseC2Pointers)
    {
        SwapSampleBytes = SwapSampleBytes, EvictDriveCache = EvictDriveCache, AlignReadOverlaps = AlignReadOverlaps,
        OverreadDiscEdges = OverreadDiscEdges, DetectCueIndexes = DetectCueIndexes
    };
    [ObservableProperty] private bool saveAlbumLogs;
    [ObservableProperty] private string latestQualityLog = "";
    [ObservableProperty] private bool qualityLogError;

    public string QualityLogsLabel => Text("QualityLogsLabel");
    public string LatestQualityLogLabel => Text("LatestQualityLogLabel");
    public string BrowseQualityLogLabel => Text("BrowseQualityLogLabel");
    public string QualityLogErrorText => Text("QualityLogError");

    private string IndependentSummary => independentResults.Count == 0 ? "" :
        Text(independentResults.Any(track => !track.Match) ? "IndependentMismatch" : "IndependentMatch");

    private string IndependentDetails => string.Join("\n", independentResults.Select(track =>
        $"{track.TrackNumber:00}  {Text(track.Match ? "IndependentMatch" : "IndependentMismatch")}"));

    private void UseQualityLog(string? path, IReadOnlyList<IndependentTrackResult> results)
    {
        verificationLogPath = path;
        if (path is not null) LatestQualityLog = path;
        independentResults = results;
        QualityLogError = false;
        RefreshVerification();
    }

    private void ShowFailureLog(Exception error)
    {
        if (RipQualityLog.FailurePath(error) is { } path) LatestQualityLog = path;
    }

    private void PersistVerification(AccurateRipResult? result, string? reason, int? offset,
        IReadOnlyList<AccurateRipTrackResult>? localChecksums)
    {
        if (!SaveAlbumLogs || verificationLogPath is null) return;
        try
        {
            LatestQualityLog = RipQualityLog.WriteVerification(verificationLogPath, result, reason, offset, localChecksums);
            QualityLogError = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Trace($"quality-log.error:{ex.GetType().Name}");
            QualityLogError = true;
        }
    }

    internal void OpenQualityLog(string path)
    {
        try
        {
            if (!string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                throw new IOException("Text report is unavailable.");
            using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException)
        { SetStatus("OpenQualityLogError"); }
    }
}
