using CDInfoWorks.Desktop.Localization;

namespace CDInfoWorks.Tests;

public sealed class UiFontTests
{
    [Theory]
    [InlineData("ja", "Yu Gothic UI")]
    [InlineData("ko", "Malgun Gothic")]
    [InlineData("zh-Hans", "Microsoft YaHei UI")]
    [InlineData("zh-Hant", "Microsoft JhengHei UI")]
    [InlineData("de", "Yu Gothic UI")]
    public void EachLanguageNamesItsOwnFontRightAfterTheLatinOne(string language, string font)
    {
        var names = UiFonts.NamesFor(language).Split(", ");
        Assert.Equal("Segoe UI", names[0]); // draws the backslash in paths as a backslash
        Assert.Equal(font, names[2]);
        Assert.Contains("Yu Gothic UI", names); // Japanese titles in every language
    }
}
