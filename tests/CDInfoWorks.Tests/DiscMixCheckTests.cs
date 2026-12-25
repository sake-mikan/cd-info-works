using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Tests;

public sealed class DiscMixCheckTests
{
    [Theory]
    [InlineData("最上静香 (CV.田所あずさ)", "三浦あずさ (CV：たかはし智秋)", true)]
    [InlineData("最上静香 (CV.田所あずさ)", "最上静香 (田所あずさ)", false)]
    [InlineData("最上静香", "最上 静香(CV:田所あずさ)", false)]
    [InlineData("田所あずさ", "最上静香 (CV.田所あずさ)", false)]
    [InlineData("最上静香", "Shizuka Mogami", false)]
    [InlineData("Shizuka Mogami", "Mogami Shizuka", false)]
    [InlineData("Shizuka Mogami", "Azusa Miura", true)]
    [InlineData("The Beatles", "Beatles", false)]
    [InlineData("Various Artists", "Azusa Miura", false)]
    [InlineData("V.A.", "三浦あずさ", false)]
    [InlineData("春日未来, 最上静香, 伊吹翼", "最上静香; 春日未来", false)]
    public void ArtistsDifferOnlyWhenNoNameMatches(string first, string second, bool different)
    {
        Assert.Equal(different, DiscMixCheck.DifferentArtists(first, second));
        Assert.Equal(different, DiscMixCheck.DifferentArtists(second, first));
    }

    [Theory]
    [InlineData("SPECIAL SOLO RECORDS", "SPECIAL SOLO RECORDS 最上静香", false)]
    [InlineData("ＴＨＥ　ＢＥＳＴ", "The Best", false)]
    [InlineData("Greatest Hits (Remastered)", "Greatest Hits [2009 Remaster]", false)]
    [InlineData("夜空の星", "Night Sky", false)]
    [InlineData("Abbey Road", "Kind of Blue", true)]
    public void TitlesDifferOnlyWhenHardlyAnythingMatches(string first, string second, bool different)
    {
        Assert.Equal(different, DiscMixCheck.DifferentTitles(first, second));
        Assert.Equal(different, DiscMixCheck.DifferentTitles(second, first));
    }
}
