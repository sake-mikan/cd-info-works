using Avalonia;
using Avalonia.Controls;

namespace CDInfoWorks.Desktop.Views;

/// <summary>
/// One line while the commands fit: the first child takes the free space and the commands sit at the right.
/// When they do not fit, everything flows onto as many lines as needed, so no command is cut off.
/// </summary>
internal sealed class ToolbarPanel : Panel
{
    private const double Spacing = 5, SmallestLead = 24;

    protected override Size MeasureOverride(Size available)
    {
        foreach (var child in Children) child.Measure(new Size(available.Width, double.PositiveInfinity));
        var places = Place(available.Width);
        return new Size(places.Length == 0 ? 0 : places.Max(place => place.Right), places.Length == 0 ? 0 : places.Max(place => place.Bottom));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var places = Place(final.Width);
        for (var index = 0; index < places.Length; index++) Children[index].Arrange(places[index]);
        return final;
    }

    private Rect[] Place(double width) => Place(Children.Select(child => child.IsVisible ? child.DesiredSize : default).ToArray(), width);

    /// <summary>A size of zero is a hidden child: it takes no room and no spacing.</summary>
    internal static Rect[] Place(IReadOnlyList<Size> sizes, double width)
    {
        var places = new Rect[sizes.Count];
        // The lead is the first child that is shown; the summary is either a text or a button.
        var lead = 0;
        while (lead < sizes.Count && sizes[lead].Width <= 0) lead++;
        if (lead == sizes.Count) return places;

        var commands = 0.0;
        for (var index = lead + 1; index < sizes.Count; index++)
            if (sizes[index].Width > 0) commands += Spacing + sizes[index].Width;
        if (commands + Math.Min(SmallestLead, sizes[lead].Width) <= width)
        {
            var height = sizes.Max(size => size.Height);
            places[lead] = new Rect(0, 0, Math.Min(sizes[lead].Width, width - commands), height);
            var right = double.IsInfinity(width) ? sizes[lead].Width + commands : width;
            for (var index = sizes.Count - 1; index > lead; index--)
            {
                if (sizes[index].Width <= 0) continue;
                places[index] = new Rect(right - sizes[index].Width, 0, sizes[index].Width, height);
                right -= sizes[index].Width + Spacing;
            }
            return places;
        }

        double x = 0, y = 0, line = 0;
        var first = lead;
        for (var index = lead; index < sizes.Count; index++)
        {
            if (sizes[index].Width <= 0) continue;
            if (x > 0 && x + sizes[index].Width > width)
            {
                SetHeight(first, index);
                (first, x, y, line) = (index, 0, y + line + 3, 0);
            }
            places[index] = new Rect(x, y, Math.Min(sizes[index].Width, width), 0);
            x += sizes[index].Width + Spacing;
            line = Math.Max(line, sizes[index].Height);
        }
        SetHeight(first, sizes.Count);
        return places;

        void SetHeight(int from, int to)
        {
            for (var index = from; index < to; index++)
                if (sizes[index].Width > 0) places[index] = places[index].WithHeight(line);
        }
    }
}
