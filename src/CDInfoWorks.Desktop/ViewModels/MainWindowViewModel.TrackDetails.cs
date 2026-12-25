using CommunityToolkit.Mvvm.ComponentModel;
using CDInfoWorks.Desktop.Settings;

namespace CDInfoWorks.Desktop.ViewModels;

/// <summary>One field of the selected track with every distinct value, never shortened.</summary>
public sealed record TrackDetailRow(string Label, IReadOnlyList<TrackDetailValue> Values);
public sealed record TrackDetailValue(IReadOnlyList<SourceBadge> Sources, string Value, bool IsAdopted);

public sealed partial class MainWindowViewModel
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SelectedTrackDetails), nameof(TrackDetailsHeading), nameof(ShowTrackDetailsHint))]
    private TrackViewModel? selectedTrack;

    private WindowLayout? layout;
    internal WindowLayout? Layout
    {
        get => layout;
        set { if (SetProperty(ref layout, value)) OnPropertyChanged(nameof(TrackDetailsHeading)); }
    }
    internal bool TrackDetailsOpen => Layout?.DetailsOpen ?? true;

    public string TrackDetailsHeading => (TrackDetailsOpen ? "▾ " : "▸ ") + Text("TrackDetails") +
        (SelectedTrack is { } track ? $" · {track.Number:00}" : "");
    public string TrackDetailsHint => Text("TrackDetailsHint");
    public bool ShowTrackDetailsHint => SelectedTrack is null;
    public string ReviewJumpTip => MetadataReviewSummary + "\n" + Text("ReviewJumpTip");

    public IReadOnlyList<TrackDetailRow> SelectedTrackDetails => SelectedTrack is not { } track ? [] :
        new[] { track.Title, track.Artist, track.Lyricist, track.Composer, track.Arranger, track.Genre }
            .Select(cell => new TrackDetailRow(Text("Field" + cell.Key.Field), cell.FullValues()))
            .Where(row => row.Values.Count > 0).ToArray();

    /// <summary>The list drops its selection when its rows are replaced; select the same track number again.</summary>
    private void KeepSelectedTrack(Action change)
    {
        var number = SelectedTrack?.Number;
        change();
        SelectedTrack = VisibleTracks.FirstOrDefault(track => track.Number == number);
    }
}
