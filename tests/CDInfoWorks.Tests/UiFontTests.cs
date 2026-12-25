using CDInfoWorks.Desktop.Localization;

namespace CDInfoWorks.Tests;

public sealed class UiFontTests
{
    [Theory]
    [InlineData("ja", '編', "Yu Gothic UI")]
    [InlineData("ko", '한', "Malgun Gothic")]
    [InlineData("ko", '静', "Yu Gothic UI")]
    [InlineData("zh-Hans", '动', "Microsoft YaHei UI")]
    [InlineData("zh-Hant", '動', "Microsoft JhengHei UI")]
    [InlineData("de", 'あ', "Yu Gothic UI")]
    public void EachLanguagePicksOneFontForItsText(string language, char character, string font)
    {
        var first = UiFonts.For(language).First(entry => entry.UnicodeRange.IsInRange(character));
        Assert.Equal(font, first.FontFamily.Name);
    }

    [Fact]
    public void TheListAvaloniaHoldsFollowsTheDisplayLanguage()
    {
        var fonts = new UiFonts();
        fonts.Use("zh-Hant");
        Assert.Equal("Microsoft JhengHei UI", fonts[0].FontFamily.Name);
        Assert.Equal(fonts.Count, fonts.Count());
    }
}
