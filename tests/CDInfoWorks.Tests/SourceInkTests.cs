using System.Globalization;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using CDInfoWorks.Desktop.ViewModels;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Tests;

public sealed class SourceInkTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly SourceBadge[] Known = [SourceBadge.For("player-discdata"), SourceBadge.For(MetadataProviderIds.MusicBrainz),
        SourceBadge.For(MetadataProviderIds.FreedbJapanese), SourceBadge.For(MetadataProviderIds.CdInfoMaster),
        SourceBadge.For(MetadataProviderIds.MusicCenter)];

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void SourceTextIsReadableOnEveryTableBackground(string theme)
    {
        var colors = Palette(theme);
        foreach (var text in Known.Append(SourceBadge.For("unknown")).Select(source => source.TextResource))
            foreach (var background in new[] { "StudioTable", "StudioStriped", "StudioSuggested", "StudioConflict" })
                Assert.True(Contrast(colors[text], colors[background]) >= 4.5, $"{theme}: {text} on {background}");
    }

    [Fact]
    public void EveryKnownSourceHasItsOwnTextColour()
    {
        Assert.Equal(Known.Length, Known.Select(source => source.TextResource).Distinct().Count());
        foreach (var theme in new[] { "Light", "Dark" })
            Assert.All(Known, source => Assert.Contains(source.TextResource, Palette(theme).Keys));
    }

    private static Dictionary<string, string> Palette(string theme, [CallerFilePath] string path = "")
    {
        var file = Path.Combine(Path.GetDirectoryName(path)!, "..", "..", "src", "CDInfoWorks.Desktop", "Themes", "ThemePalette.axaml");
        return XDocument.Load(file).Descendants().Single(node => (string?)node.Attribute(X + "Key") == theme).Elements()
            .Where(node => node.Name.LocalName == "SolidColorBrush")
            .ToDictionary(node => (string)node.Attribute(X + "Key")!, node => node.Value);
    }

    private static double Contrast(string first, string second)
    {
        var (a, b) = (Luminance(first), Luminance(second));
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    }

    private static double Luminance(string color)
    {
        double Channel(int start)
        {
            var value = int.Parse(color.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255d;
            return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        }
        return .2126 * Channel(1) + .7152 * Channel(3) + .0722 * Channel(5);
    }
}
