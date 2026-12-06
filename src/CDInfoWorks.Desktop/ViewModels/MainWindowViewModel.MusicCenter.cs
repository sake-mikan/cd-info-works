using System.Globalization;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Metadata;

namespace CDInfoWorks.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private MusicCenterImport? musicCenterImport;
    [ObservableProperty] private string musicCenterRecycleNotice = "";
    internal Func<IReadOnlyList<AudioTagFileReference>, string, Task<bool>>? ConfirmMusicCenterRecycle { get; set; }
    internal Func<IReadOnlyList<AudioTagFileReference>, IReadOnlyList<string>, CancellationToken, Task<int>>? RecycleMusicCenterFiles { get; set; }

    public string ImportMusicCenterLabel => Text("MusicCenterBeforeRip");
    public string ImportMusicCenterHint => Text("MusicCenterBeforeRipHint");
    public bool CanImportMusicCenter => IsIdle && toc is not null && DiscId.Length > 0;
    internal void ReportMusicCenterFolderError() => SetStatus("TagTransferFailed");

    private IReadOnlyDictionary<int, AudioTagChange>? MusicCenterWavTags()
    {
        if (!comparedCandidates.Any(candidate => candidate.Source.ProviderId == MetadataProviderIds.MusicCenter)) return null;
        var chosen = IncludeCover ? ChosenOutputCover : null;
        var image = chosen is null ? null : new AudioTagImage(chosen.Bytes, chosen.Extension == ".png" ? "image/png" : "image/jpeg");
        return ReviewedTags().ToDictionary(track => track.Key, track =>
            new AudioTagChange(AudioTagEditor.ProjectFields(null, track.Value).ToArray(), image is not null, image));
    }

    internal async Task<bool> ImportMusicCenterAsync(string folder)
    {
        if (!CanImportMusicCenter) return false;
        var disc = toc!;
        var loaded = false;
        await RunAsync("MusicCenterReading", async token =>
        {
            try
            {
                var imported = await Task.Run(() => MusicCenterDiscMetadata.ReadWithFiles(folder, disc, token), token);
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(toc, disc)) return;
                musicCenterImport = imported;
                MusicCenterRecycleNotice = "";
                ReplaceProviderCandidates(MetadataProviderIds.MusicCenter, [imported.Candidate], checkOnImport: true);
                SetChoicesState("SavedChoiceDirty");
                SetStatus("MusicCenterCandidateReady");
                loaded = true;
            }
            catch (TagTransferException exception) when (exception.Failure == TagTransferFailure.NoSourceFiles)
            { SetStatus("TagTransferNoSourceFiles"); }
            catch (TagTransferException)
            { SetStatus("MusicCenterDiscMismatch"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { ReportMusicCenterFolderError(); }
        });
        return loaded;
    }

    private MusicCenterImport? SelectedMusicCenterImport(IEnumerable<MetadataCandidate> candidates) =>
        musicCenterImport is { } imported && candidates.Any(candidate => candidate.Id == imported.Candidate.Id) ? imported : null;

    private async Task OfferMusicCenterRecycleAsync(MusicCenterImport? imported, IReadOnlyList<string> savedFiles, CancellationToken token)
    {
        if (imported is null || !ReferenceEquals(imported, musicCenterImport) || imported.Files.Count == 0 ||
            imported.Files.Count != savedFiles.Count || token.IsCancellationRequested ||
            ConfirmMusicCenterRecycle is not { } confirm || RecycleMusicCenterFiles is not { } recycle)
            return;

        try
        {
            var outputFolder = Path.GetDirectoryName(savedFiles[0])!;
            if (!await confirm(imported.Files, outputFolder) || token.IsCancellationRequested ||
                !ReferenceEquals(imported, musicCenterImport)) return;
            musicCenterImport = null;
            var moved = await recycle(imported.Files, savedFiles, token);
            MusicCenterRecycleNotice = FormatText(moved == imported.Files.Count ? "MusicCenterRecycled" : "MusicCenterRecycleIncomplete",
                moved, imported.Files.Count);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or InvalidOperationException)
        {
            MusicCenterRecycleNotice = Text("MusicCenterRecycleUnavailable");
        }
    }
}
