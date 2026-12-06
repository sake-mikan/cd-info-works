using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Metadata;

namespace CDInfoWorks.Tests;

public sealed class NameSeparatorTests
{
    [Fact]
    public void NamesAreJoinedWithCommaSpaceInSourceOrder()
    {
        Assert.Equal("家原正樹, Lauren Kaori", MetadataComparison.JoinNames(["家原正樹", " Lauren Kaori ", "家原正樹", "", null]));
    }

    [Theory]
    [InlineData("家原正樹, Lauren Kaori", "家原正樹 / Lauren Kaori")]
    [InlineData("家原正樹, Lauren Kaori", "Lauren Kaori; 家原正樹")]
    [InlineData("家原正樹, Lauren Kaori", "Lauren Kaori、家原正樹")]
    public void CreditsMatchAcrossSeparatorsAndOrder(string a, string b) =>
        Assert.Equal(MetadataComparison.Key(MetadataField.Composer, a), MetadataComparison.Key(MetadataField.Composer, b));

    [Fact]
    public void CommasInsideNamesAreNotSeparators()
    {
        var hifumi = "グシミヤギ ヒデユキ (Hifumi,inc.)";
        Assert.NotEqual(MetadataComparison.Key(MetadataField.Composer, hifumi),
            MetadataComparison.Key(MetadataField.Composer, "グシミヤギ ヒデユキ (Hifumi, inc.)"));
        Assert.NotEqual(MetadataComparison.Key(MetadataField.TrackTitle, "A, B"), MetadataComparison.Key(MetadataField.TrackTitle, "B, A"));
        Assert.NotEqual(MetadataComparison.Key(MetadataField.Composer, "A, B", ignoreNameOrder: false),
            MetadataComparison.Key(MetadataField.Composer, "B, A", ignoreNameOrder: false));
    }

    [Fact]
    public void SortValuesAreWrittenAsOneValue()
    {
        var fields = AudioTagEditor.ProjectFields(null, new Dictionary<string, string>
        {
            ["artistsort"] = "カワグチリナ, ソフランダイチ",
            ["composersort"] = "イエハラマサキ; ローレンカオリ"
        }).ToArray();
        Assert.Equal(["カワグチリナ, ソフランダイチ"], fields.Single(field => field.Field == AudioTagField.ArtistSort).Values);
        Assert.Equal(["イエハラマサキ; ローレンカオリ"], fields.Single(field => field.Field == AudioTagField.ComposerSort).Values);
    }
}
