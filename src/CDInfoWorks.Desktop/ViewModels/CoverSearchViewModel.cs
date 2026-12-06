using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Metadata.MusicBrainz;

namespace CDInfoWorks.Desktop.ViewModels;

public sealed partial class CoverSearchViewModel : ObservableObject
{
    private readonly MainWindowViewModel main;
    private readonly Func<string, string, CancellationToken, Task<IReadOnlyList<CoverRelease>>> search;
    private readonly Func<Guid, CancellationToken, Task<FrontCover?>> loadCover;
    private CancellationTokenSource? pendingCover;
    private FrontCover? chosen;
    private bool closed;

    internal CoverSearchViewModel(MainWindowViewModel main, MetadataCandidate candidate,
        Func<string, string, CancellationToken, Task<IReadOnlyList<CoverRelease>>> search,
        Func<Guid, CancellationToken, Task<FrontCover?>> loadCover)
    {
        this.main = main;
        this.search = search;
        this.loadCover = loadCover;
        album = candidate.Fields.GetValueOrDefault(new(MetadataField.AlbumTitle)) ?? candidate.Release?.Title ?? "";
        artist = candidate.Fields.GetValueOrDefault(new(MetadataField.AlbumArtist)) ?? "";
    }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SearchCommand)), NotifyCanExecuteChangedFor(nameof(OpenGoogleCommand))]
    private string album;
    [ObservableProperty] private string artist;
    [ObservableProperty] private IReadOnlyList<CoverRelease> releases = [];
    [ObservableProperty] private CoverRelease? selected;
    [ObservableProperty] private string status = "";
    [ObservableProperty] private string previewStatus = "";
    [ObservableProperty] private Bitmap? preview;

    internal FrontCover? Chosen => chosen;
    public bool CanUse => chosen is not null;
    public string Title => main.CoverSearchLabel;
    public string AlbumLabel => main.Text("CoverSearchAlbum");
    public string ArtistLabel => main.Text("CoverSearchArtist");
    public string SearchLabel => main.Text("CoverSearchRun");
    public string GoogleLabel => main.Text("CoverSearchGoogle");
    public string UseLabel => main.Text("CoverSearchUse");
    public string CancelLabel => main.CancelLabel;

    private bool HasAlbum() => !string.IsNullOrWhiteSpace(Album);

    [RelayCommand(CanExecute = nameof(HasAlbum), IncludeCancelCommand = true)]
    private async Task SearchAsync(CancellationToken token)
    {
        Selected = null;
        Releases = [];
        Status = main.Text("CoverSearching");
        try
        {
            var result = await search(Album, Artist, token);
            if (closed || token.IsCancellationRequested) return;
            Releases = result;
            Status = main.Text(result.Count == 0 ? "CoverSearchNone" : "CoverSearchFound");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (MetadataProviderException ex)
        {
            if (!closed) Status = main.Text("Error" + ex.Error) + (ex.StatusCode is int code ? $" (HTTP {code})" : "");
        }
    }

    [RelayCommand(CanExecute = nameof(HasAlbum))]
    private void OpenGoogle()
    {
        var query = Uri.EscapeDataString($"{Album.Trim()} {Artist.Trim()} album cover");
        try
        {
            using var browser = Process.Start(new ProcessStartInfo($"https://www.google.com/search?tbm=isch&q={query}") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        { Status = main.Text("CoverBrowserError"); }
    }

    partial void OnSelectedChanged(CoverRelease? value)
    {
        ClearPreview();
        if (closed || value is null) return;
        var request = new CancellationTokenSource();
        pendingCover = request;
        PreviewStatus = main.Text("CoverPreviewLoading");
        _ = PreviewAsync(value.Id, request);
    }

    private async Task PreviewAsync(Guid id, CancellationTokenSource request)
    {
        try
        {
            await Task.Delay(200, request.Token);
            var cover = await loadCover(id, request.Token);
            if (!ReferenceEquals(pendingCover, request)) return;
            if (cover is null) { PreviewStatus = main.Text("CoverPreviewNone"); return; }
            Preview = MainWindowViewModel.DecodeCover(cover);
            chosen = cover;
            OnPropertyChanged(nameof(CanUse));
            PreviewStatus = main.Text("CoverPreviewReady");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
        {
            if (ReferenceEquals(pendingCover, request)) PreviewStatus = main.Text("CoverPreviewUnavailable");
        }
        finally
        {
            if (ReferenceEquals(pendingCover, request)) pendingCover = null;
            request.Dispose();
        }
    }

    private void ClearPreview()
    {
        var pending = pendingCover;
        pendingCover = null;
        pending?.Cancel();
        var previous = Preview;
        Preview = null;
        previous?.Dispose();
        PreviewStatus = "";
        chosen = null;
        OnPropertyChanged(nameof(CanUse));
    }

    internal void Stop()
    {
        closed = true;
        SearchCancelCommand.Execute(null);
        ClearPreview();
    }
}
