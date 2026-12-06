using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Metadata.MusicBrainz;

namespace CDInfoWorks.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly CoverArtArchive? artwork;
    private CancellationTokenSource? previewCancellation;
    private string? coverStatus;
    private FrontCover? manualCover;
    private FrontCover? visibleCover;
    private FrontCover? ChosenOutputCover => manualCover ?? (CoverSource?.EmbeddedCover is not null ? visibleCover : null);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasCoverPreview))]
    private Bitmap? coverPreview;
    public bool HasCoverPreview => CoverPreview is not null;
    public string CoverDropLabel => Text("CoverDropLabel");
    public string CoverActionsLabel => Text("CoverActionsLabel");

    public string CoverPreviewStatus => Text(coverStatus ?? "CoverPreviewEmpty");
    public string CoverDimensions => ImageDetails.Describe(visibleCover?.Bytes);
    public string CoverEmbedStatus => Text(IncludeCover ? "CoverEmbeddedOn" : "CoverEmbeddedOff");
    public string CoverResolutionWarning => ImageDetails.Dimensions(visibleCover?.Bytes) is (var width, var height) &&
        width > 0 && (width < 300 || height < 300) ? Text("CoverLowResolution") : "";
    public string CoverSearchLabel => Text("CoverSearchLabel");
    public string CoverImportLabel => Text("CoverImportLabel");
    public string CoverResetLabel => Text("CoverResetLabel");
    public string CoverHeading => Text("CoverHeading");
    public string CoverPasteLabel => Text("CoverPasteLabel");
    public string CoverDropHint => Text("CoverDropHint");
    public bool CanChooseCover => IsIdle && SelectedMetadata is not null;
    public bool CanImportCover => IsIdle && (toc is not null || SelectedMetadata is not null);
    public bool HasManualCover => manualCover is not null;
    internal int CoverRevision { get; private set; }

    private void SetCoverStatus(string? value)
    {
        coverStatus = value;
        OnPropertyChanged(nameof(CoverPreviewStatus));
        OnPropertyChanged(nameof(CoverDimensions));
        OnPropertyChanged(nameof(CoverResolutionWarning));
    }

    private void StartCoverPreview(MetadataCandidate? candidate)
    {
        CoverRevision++;
        StopCoverPreview();
        manualCover = null;
        OnPropertyChanged(nameof(HasManualCover));
        OnPropertyChanged(nameof(CanChooseCover));
        OnPropertyChanged(nameof(CanImportCover));
        if (candidate?.EmbeddedCover is { } embedded)
        {
            try
            {
                var cover = FrontCover.FromBytes(embedded.Data);
                CoverPreview = DecodeCover(cover);
                visibleCover = cover;
                SetCoverStatus("CoverMusicCenter");
            }
            catch (InvalidDataException) { SetCoverStatus("CoverPreviewUnavailable"); }
            return;
        }
        if (artwork is null || CoverArtArchive.ExactReleaseId(candidate) is not Guid id) return;
        var request = new CancellationTokenSource();
        previewCancellation = request;
        SetCoverStatus("CoverPreviewLoading");
        _ = LoadCoverPreviewAsync(id, request);
    }

    private async Task LoadCoverPreviewAsync(Guid id, CancellationTokenSource request)
    {
        try
        {
            // Rapid up/down selection should only fetch the candidate that stays selected.
            await Task.Delay(TimeSpan.FromMilliseconds(250), request.Token);
            var result = await artwork!.GetFrontAsync(id, request.Token);
            if (!ReferenceEquals(previewCancellation, request)) return;
            if (result is null) { SetCoverStatus("CoverPreviewNone"); return; }
            CoverPreview = DecodeCover(result);
            visibleCover = result;
            SetCoverStatus("CoverPreviewReady");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception)
        {
            if (ReferenceEquals(previewCancellation, request)) SetCoverStatus("CoverPreviewUnavailable");
        }
        finally
        {
            if (ReferenceEquals(previewCancellation, request)) previewCancellation = null;
            request.Dispose();
        }
    }

    internal CoverSearchViewModel CreateCoverSearch(MetadataCandidate candidate) =>
        new(this, candidate, (album, artist, token) =>
            ((MusicBrainzProvider)providerFactory!()).SearchCoverReleasesAsync(album, artist, token),
            (id, token) => artwork!.GetFrontAsync(id, token));

    internal async Task ImportCoverAsync(string path, int revision)
    {
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, useAsync: true);
            if (file.Length is <= 0 or > FrontCover.MaximumBytes) throw new InvalidDataException();
            var bytes = new byte[(int)file.Length];
            await file.ReadExactlyAsync(bytes);
            ImportCoverBytes(bytes, revision, "CoverLocal");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            ReportCoverImportError(revision);
        }
    }

    internal void ImportCoverBytes(byte[] bytes, int revision, string source)
    {
        if (CanImportCover && CoverRevision == revision)
            SetManualCover(FrontCover.FromBytes(bytes), source);
    }

    internal void ReportCoverImportError(int revision)
    {
        if (CanImportCover && CoverRevision == revision) SetStatus("CoverImportError");
    }

    internal void SetManualCover(FrontCover cover, string source)
    {
        var bitmap = DecodeCover(cover);
        CoverRevision++;
        StopCoverPreview();
        manualCover = cover;
        CoverPreview = bitmap;
        visibleCover = cover;
        SetCoverStatus(source);
        OnPropertyChanged(nameof(HasManualCover));
    }

    internal void ResetCover() => StartCoverPreview(CoverSource);

    internal static Bitmap DecodeCover(FrontCover cover)
    {
        try
        {
            using var input = new MemoryStream(cover.Bytes, writable: false);
            return Bitmap.DecodeToWidth(input, 320);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException)
        { throw new InvalidDataException("Invalid cover image.", ex); }
    }

    public void StopCoverPreview()
    {
        var pending = previewCancellation;
        previewCancellation = null;
        pending?.Cancel();
        var old = CoverPreview;
        CoverPreview = null;
        visibleCover = null;
        old?.Dispose();
        SetCoverStatus(null);
    }
}
