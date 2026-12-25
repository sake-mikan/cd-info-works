using Avalonia;
using CDInfoWorks.Desktop.Views;

namespace CDInfoWorks.Tests;

public sealed class ToolbarPanelTests
{
    private static readonly Size[] Sizes = [new(0, 0), new(200, 20), new(100, 30), new(0, 0), new(150, 32)];

    [Fact]
    public void CommandsStayAtTheRightOnOneLineAndTheSummaryShrinks()
    {
        var places = ToolbarPanel.Place(Sizes, 360);
        Assert.Equal(new Rect(0, 0, 100, 32), places[1]);
        Assert.Equal(new Rect(105, 0, 100, 32), places[2]);
        Assert.Equal(new Rect(210, 0, 150, 32), places[4]);
        Assert.Equal(default, places[3]);
    }

    [Theory]
    [InlineData(270)]
    [InlineData(220)]
    [InlineData(120)]
    public void NothingIsCutOffOrOverlapsWhenTheCommandsDoNotFit(double width)
    {
        var places = ToolbarPanel.Place(Sizes, width).Where(place => place.Width > 0).ToArray();
        Assert.Equal(3, places.Length);
        Assert.All(places, place => Assert.True(place.Right <= width));
        Assert.True(places[^1].Y > 0);
        for (var a = 0; a < places.Length; a++)
            for (var b = a + 1; b < places.Length; b++) Assert.False(places[a].Intersects(places[b]));
    }
}
