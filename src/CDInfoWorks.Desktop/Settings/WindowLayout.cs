namespace CDInfoWorks.Desktop.Settings;

/// <summary>Main window sizes the user changed by dragging. Null values keep the built-in size.</summary>
internal sealed record WindowLayout
{
    /// <summary>The candidate list's share of the width it splits with the track list.</summary>
    public double? CandidateShare { get; init; }
    public double? CoverWidth { get; init; }
    public double? DetailsHeight { get; init; }
    public bool DetailsOpen { get; init; } = true;
    /// <summary>Dragged track list columns, by column index.</summary>
    public IReadOnlyDictionary<int, double>? TrackWidths { get; init; }
}
