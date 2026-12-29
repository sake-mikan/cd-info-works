using CDInfoWorks.Domain.Encoding;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Exporting;

namespace CDInfoWorks.Tests;

public sealed class TitleSlashTests
{
    [Theory]
    [InlineData("シュガーソルト / ハイメンテナンスガール", false, "シュガーソルト_ハイメンテナンスガール")]
    [InlineData("シュガーソルト / ハイメンテナンスガール", true, "シュガーソルト／ハイメンテナンスガール")]
    [InlineData("シュガーソルト ／ ハイメンテナンスガール", false, "シュガーソルト／ハイメンテナンスガール")]
    [InlineData("A / B / C", false, "A_B_C")]
    [InlineData("graphite/diamond", false, "graphite_diamond")]
    [InlineData("graphite/diamond", true, "graphite／diamond")]
    [InlineData("A _ B - C", false, "A _ B - C")]
    public void NamesDropTheSpacesAroundASeparator(string title, bool fullWidth, string expected)
    {
        var selections = Selections(title);
        Assert.Equal(expected, ExportNaming.AlbumPath("{album}", null, AudioFormat.Flac, 1, selections, useFullWidthCharacters: fullWidth));
        Assert.Equal("01 - " + expected,
            ExportNaming.TrackName("{track:00} - {title}", null, AudioFormat.Flac, 1, 1, selections, useFullWidthCharacters: fullWidth));
        Assert.Equal(title, selections[new(MetadataField.TrackTitle, 1)].Value);
    }

    [Fact]
    public void SlashesInTheTemplateAreKept()
    {
        var selections = Selections("A / B");
        Assert.Equal(Path.Combine("FLAC", "A_B"), ExportNaming.AlbumPath("{format} / {album}", null, AudioFormat.Flac, 1, selections));
        Assert.Equal("A／B ／ 01",
            ExportNaming.TrackName("{title} / {track:00}", null, AudioFormat.Flac, 1, 1, selections, useFullWidthCharacters: true));
    }

    [Theory]
    [InlineData(MetadataField.AlbumTitle)]
    [InlineData(MetadataField.TrackTitle)]
    [InlineData(MetadataField.AlbumSort)]
    [InlineData(MetadataField.TitleSort)]
    public void TitlesMatchWhateverTheSpacingAroundASlash(MetadataField field)
    {
        var key = MetadataComparison.Key(field, "A / B");
        foreach (var same in new[] { "A/B", "A／B", "A ／ B", "A/ B" }) Assert.Equal(key, MetadataComparison.Key(field, same));
        foreach (var other in new[] { "A B", "AB", "B / A", "A, B" }) Assert.NotEqual(key, MetadataComparison.Key(field, other));
    }

    [Fact]
    public void ASlashInsideAnArtistNameIsStillNotASeparator() =>
        Assert.NotEqual(MetadataComparison.Key(MetadataField.TrackArtist, "A / B"), MetadataComparison.Key(MetadataField.TrackArtist, "A/B"));

    private static Dictionary<FieldKey, FieldSelection> Selections(string title) => new()
    {
        [new(MetadataField.AlbumTitle)] = new(title, ValueOrigin.User, null),
        [new(MetadataField.TrackTitle, 1)] = new(title, ValueOrigin.User, null)
    };
}
