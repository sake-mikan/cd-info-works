using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CDInfoWorks.Desktop.Settings;
using CDInfoWorks.Desktop.ViewModels;

namespace CDInfoWorks.Desktop.Views;

public partial class MainWindow
{
    private const double DefaultCandidateShare = 0.22, DefaultCoverWidth = 218, DefaultDetailsHeight = 140, MaxDefaultDetailsHeight = 260, MinDetailsHeight = 60, MinListHeight = 56;
    private MainWindowViewModel? layoutModel;
    private WindowLayout? savedLayout;

    private void InitializeLayout()
    {
        foreach (var name in new[] { "CandidateSplitter", "CoverSplitter", "DetailsSplitter" })
        {
            var splitter = this.FindControl<GridSplitter>(name)!;
            var details = name == "DetailsSplitter";
            splitter.DragCompleted += (_, _) => CapturePaneSizes(details);
            splitter.KeyUp += (_, _) => CapturePaneSizes(details);
        }
        this.FindControl<Grid>("TrackPane")!.SizeChanged += (_, e) => { if (e.HeightChanged) ApplyLayout(); };
        this.FindControl<ToolbarPanel>("MetadataToolbar")!.SizeChanged += (_, e) => { if (e.HeightChanged) ApplyLayout(); };
        // The cells are buttons and keep the press to themselves, so select their row here.
        var list = this.FindControl<ListBox>("TrackList")!;
        list.AddHandler(PointerPressedEvent, SelectTrackRow, RoutingStrategies.Tunnel);
        list.AddHandler(GotFocusEvent, SelectTrackRow, RoutingStrategies.Bubble, handledEventsToo: true);
        DataContextChanged += (_, _) =>
        {
            if (layoutModel is not null) layoutModel.PropertyChanged -= LayoutModelChanged;
            layoutModel = DataContext as MainWindowViewModel;
            if (layoutModel is null) return;
            layoutModel.PropertyChanged += LayoutModelChanged;
            savedLayout = layoutModel.Layout;
            ApplyLayout();
            RestoreTrackWidths();
        };
        Closing += (_, _) => SaveLayout();

        void SelectTrackRow(object? sender, RoutedEventArgs e)
        {
            if ((e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is TrackViewModel track)
                list.SelectedItem = track;
        }
    }

    private void LayoutModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.Layout) or nameof(MainWindowViewModel.HasComparisons)
            or nameof(MainWindowViewModel.VisibleTracks)) ApplyLayout();
        // Resetting the settings also resets the columns.
        if (e.PropertyName == nameof(MainWindowViewModel.Layout) && layoutModel!.Layout is null) RestoreTrackWidths();
    }

    private void ApplyLayout()
    {
        var layout = layoutModel?.Layout;
        var panes = this.FindControl<Grid>("PaneGrid")!.ColumnDefinitions;
        var share = Math.Clamp(layout?.CandidateShare ?? DefaultCandidateShare, 0.05, 0.8);
        panes[0].Width = new GridLength(share * 100, GridUnitType.Star);
        panes[2].Width = new GridLength((1 - share) * 100, GridUnitType.Star);
        panes[4].Width = new GridLength(Math.Clamp(layout?.CoverWidth ?? DefaultCoverWidth, panes[4].MinWidth, panes[4].MaxWidth));

        var shown = layoutModel?.HasComparisons == true;
        // In the smallest windows the list comes first: the full text, then its heading, make room for it.
        var pane = this.FindControl<Grid>("TrackPane")!.Bounds.Height;
        var available = pane > 0 ? AvailableForRows(pane) : double.PositiveInfinity;
        var open = shown && layoutModel!.TrackDetailsOpen && available >= MinListHeight + MinDetailsHeight;
        var rows = this.FindControl<Grid>("TrackPane")!.RowDefinitions;
        rows[3].MinHeight = open ? MinListHeight : 0;
        rows[5].MinHeight = open ? MinDetailsHeight : 0;
        rows[5].Height = open ? new GridLength(Math.Clamp(layout?.DetailsHeight ?? AutomaticDetailsHeight(), MinDetailsHeight, 1000)) : GridLength.Auto;
        this.FindControl<GridSplitter>("DetailsSplitter")!.IsVisible = open;
        this.FindControl<Border>("TrackDetailsPane")!.IsVisible = shown && available >= MinListHeight;
        this.FindControl<ScrollViewer>("TrackDetailsBody")!.IsVisible = open;
    }

    /// <summary>Until the user sets a height, the full-text pane takes the space a short track list leaves empty.</summary>
    private double AutomaticDetailsHeight()
    {
        var pane = this.FindControl<Grid>("TrackPane")!;
        const double rowHeight = 26;
        return DetailsHeightFor(AvailableForRows(pane.Bounds.Height), (layoutModel?.VisibleTracks.Count() ?? 0) * rowHeight);
    }

    /// <summary>What the headings, the splitter and a wrapped toolbar leave for the track list and the full text.</summary>
    private double AvailableForRows(double paneHeight)
    {
        const double headersAndSplitter = 130, oneLineToolbar = 32;
        return paneHeight - headersAndSplitter - Math.Max(0, this.FindControl<ToolbarPanel>("MetadataToolbar")!.Bounds.Height - oneLineToolbar);
    }

    /// <summary>In a short window the track list keeps the larger part.</summary>
    internal static double DetailsHeightFor(double available, double rows) =>
        Math.Clamp(available - rows, Math.Clamp(available * 0.3, MinDetailsHeight, DefaultDetailsHeight), MaxDefaultDetailsHeight);

    private void RestoreTrackWidths()
    {
        fittedTrackWidths.Clear();
        foreach (var (column, width) in layoutModel?.Layout?.TrackWidths ?? new Dictionary<int, double>())
            if (column >= 0 && column < DefaultTrackWidths.Length) fittedTrackWidths[column] = ClampTrackWidth(width);
        ApplyTrackColumnWidths(this.FindControl<Grid>("TrackColumnHeaders")!, this.FindControl<ListBox>("TrackList")!.Scroll?.Viewport.Width ?? 0);
    }

    private void CapturePaneSizes(bool detailsMoved)
    {
        if (layoutModel is not { } vm) return;
        var panes = this.FindControl<Grid>("PaneGrid")!.ColumnDefinitions;
        var details = this.FindControl<Grid>("TrackPane")!.RowDefinitions[5];
        vm.Layout = (vm.Layout ?? new()) with
        {
            CandidateShare = panes[0].Width.Value / (panes[0].Width.Value + panes[2].Width.Value),
            CoverWidth = panes[4].Width.Value,
            DetailsHeight = detailsMoved && details.Height.IsAbsolute ? details.Height.Value : vm.Layout?.DetailsHeight
        };
    }

    private void ToggleTrackDetails(object? sender, RoutedEventArgs e)
    {
        if (layoutModel is { } vm) vm.Layout = (vm.Layout ?? new()) with { DetailsOpen = !vm.TrackDetailsOpen };
    }

    private void SaveLayout()
    {
        if (layoutModel is not { } vm || vm.Layout == savedLayout) return;
        try
        {
            SettingsStore.Save(SettingsStore.Load() with { Layout = vm.Layout });
            savedLayout = vm.Layout;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
