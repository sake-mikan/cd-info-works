using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using CDInfoWorks.Desktop.ViewModels;

namespace CDInfoWorks.Desktop.Views;

public partial class MainWindow
{
    private static readonly double[] DefaultTrackWidths = [54, 184, 148, 86, 86, 86, 86, 100];
    private readonly Dictionary<int, double> fittedTrackWidths = [];

    private void InitializeTrackColumns()
    {
        var list = this.FindControl<ListBox>("TrackList")!;
        var headers = this.FindControl<Grid>("TrackColumnHeaders")!;
        var viewport = this.FindControl<Canvas>("TrackHeaderViewport")!;
        ApplyTrackColumnWidths(headers, 0);
        list.AddHandler(ScrollViewer.ScrollChangedEvent, (_, e) =>
        {
            if (list.Scroll is not ScrollViewer scroll || !ReferenceEquals(e.Source, scroll)) return;
            Canvas.SetLeft(headers, -scroll.Offset.X);
            if (viewport.Width != scroll.Viewport.Width)
            {
                viewport.Width = scroll.Viewport.Width;
                ApplyTrackColumnWidths(headers, viewport.Width);
            }
        });
    }

    private void ApplyTrackColumnWidths(Grid headers, double viewportWidth)
    {
        var extra = Math.Max(0, Math.Floor(viewportWidth - DefaultTrackWidths.Sum()));
        var titleExtra = Math.Floor(extra * 0.55);
        for (var index = 0; index < DefaultTrackWidths.Length; index++)
        {
            var extraWidth = index switch { 1 => titleExtra, 2 => extra - titleExtra, _ => 0 };
            headers.ColumnDefinitions[index].Width = new GridLength(
                fittedTrackWidths.GetValueOrDefault(index, DefaultTrackWidths[index] + extraWidth));
        }
    }

    private (int Column, double Start, double Width, bool Moved)? columnDrag;

    private void StartColumnDrag(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border divider || !e.GetCurrentPoint(divider).Properties.IsLeftButtonPressed) return;
        var headers = this.FindControl<Grid>("TrackColumnHeaders")!;
        var column = Grid.GetColumn(divider);
        columnDrag = (column, e.GetPosition(headers).X, headers.ColumnDefinitions[column].ActualWidth, false);
        e.Pointer.Capture(divider);
    }

    private void DragColumn(object? sender, PointerEventArgs e)
    {
        if (columnDrag is not { } drag || !ReferenceEquals(e.Pointer.Captured, sender)) return;
        var headers = this.FindControl<Grid>("TrackColumnHeaders")!;
        var moved = e.GetPosition(headers).X - drag.Start;
        // A double-click also moves a little; that must not count as a drag.
        if (!drag.Moved && Math.Abs(moved) < 3) return;
        columnDrag = drag with { Moved = true };
        fittedTrackWidths[drag.Column] = ClampTrackWidth(Math.Round(drag.Width + moved));
        ApplyTrackColumnWidths(headers, this.FindControl<ListBox>("TrackList")!.Scroll?.Viewport.Width ?? 0);
    }

    private void EndColumnDrag(object? sender, PointerReleasedEventArgs e)
    {
        if (columnDrag is not { } drag) return;
        columnDrag = null;
        e.Pointer.Capture(null);
        if (!drag.Moved || DataContext is not MainWindowViewModel vm) return;
        vm.Layout = (vm.Layout ?? new()) with
        {
            TrackWidths = new Dictionary<int, double>(vm.Layout?.TrackWidths ?? new Dictionary<int, double>())
            { [drag.Column] = fittedTrackWidths[drag.Column] }
        };
    }

    private static double ClampTrackWidth(double width) => Math.Clamp(width, 36, 1500);

    private void AutoFitTrackColumn(object? sender, TappedEventArgs e)
    {
        if (sender is not Border divider || DataContext is not MainWindowViewModel vm) return;
        var headers = this.FindControl<Grid>("TrackColumnHeaders")!;
        var list = this.FindControl<ListBox>("TrackList")!;
        var column = Grid.GetColumn(divider);
        var heading = headers.Children.OfType<TextBlock>().Single(element => Grid.GetColumn(element) == column);
        var culture = CultureInfo.GetCultureInfo(vm.Language);
        var headingFace = new Typeface(heading.FontFamily, heading.FontStyle, heading.FontWeight, heading.FontStretch);
        var rowFace = new Typeface(list.FontFamily, list.FontStyle, list.FontWeight, list.FontStretch);
        var width = Measure(heading.Text ?? "", headingFace, heading.FontSize) + heading.Margin.Left + heading.Margin.Right;

        foreach (var track in vm.VisibleTracks)
        {
            if (column == 0)
            {
                width = Math.Max(width, Measure(track.Number.ToString(culture), rowFace, list.FontSize) + 30);
                continue;
            }

            var cell = column switch
            {
                1 => track.Title,
                2 => track.Artist,
                3 => track.Lyricist,
                4 => track.Composer,
                5 => track.Arranger,
                6 => track.Genre,
                _ => track.Duration
            };
            if (!cell.ShowCell) continue;

            var marks = cell.SourceMarks;
            var marksWidth = marks.Count == 0 ? 0 : marks.Sum(mark => Measure(mark.Symbol, rowFace, 8)) + (marks.Count - 1) * 2 + 3;
            // Allow for the cell margin, button padding and conflict border.
            var cellWidth = Measure(cell.Value, rowFace, list.FontSize) + marksWidth + 16;
            width = Math.Max(width, cellWidth);
        }

        fittedTrackWidths[column] = Math.Ceiling(width);
        ApplyTrackColumnWidths(headers, list.Scroll?.Viewport.Width ?? 0);
        e.Handled = true;

        double Measure(string value, Typeface typeface, double size) =>
            new FormattedText(value, culture, list.FlowDirection, typeface, size, Brushes.Black).WidthIncludingTrailingWhitespace;
    }
}
