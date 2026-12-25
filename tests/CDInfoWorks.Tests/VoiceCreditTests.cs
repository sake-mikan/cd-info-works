using System.Collections.Immutable;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Tests;

public sealed class VoiceCreditTests
{
    private static MetadataCandidate Candidate(string artist) => new(Guid.NewGuid(), new("musicbrainz", "r", null, DateTimeOffset.UnixEpoch),
        ImmutableDictionary<FieldKey, string>.Empty.Add(new(MetadataField.TrackArtist, 1), artist));

    [Theory]
    [InlineData("最上静香 (CV.田所あずさ)", "最上静香 (田所あずさ)")]
    [InlineData("最上静香 (CV:田所あずさ)", "最上静香 (田所あずさ)")]
    [InlineData("最上静香（ＣＶ：田所あずさ）", "最上静香（田所あずさ）")]
    [InlineData("最上静香 (cv. 田所あずさ)", "最上静香 (田所あずさ)")]
    [InlineData("最上静香 [C.V.田所あずさ]", "最上静香 [田所あずさ]")]
    [InlineData("最上静香 (CV田所あずさ)", "最上静香 (田所あずさ)")]
    [InlineData("Shizuka (CV Azusa Tadokoro)", "Shizuka (Azusa Tadokoro)")]
    [InlineData("A (CV.甲), B (CV.乙)", "A (甲), B (乙)")]
    [InlineData("ユニット (CV.甲, CV.乙、CV:丙)", "ユニット (甲, 乙、丙)")]
    [InlineData("Band (CVS)", "Band (CVS)")]
    [InlineData("Band (CV)", "Band (CV)")]
    [InlineData("Band (CV.)", "Band (CV.)")]
    [InlineData("CV.田所あずさ", "CV.田所あずさ")]
    [InlineData("CVLTE", "CVLTE")]
    [InlineData("最上静香 (田所あずさ)", "最上静香 (田所あずさ)")]
    public void RemovesOnlyMarkersInsideBrackets(string value, string expected) => Assert.Equal(expected, VoiceCredit.Remove(value));

    [Theory]
    [InlineData("最上静香 (田所あずさ)", "最上静香 (CV.田所あずさ)")]
    [InlineData("最上静香(田所 あずさ)", "最上静香(CV.田所 あずさ)")]
    [InlineData("最上静香 (CV：田所あずさ)", "最上静香 (CV.田所あずさ)")]
    [InlineData("三浦あずさ (CV：たかはし智秋)", "三浦あずさ (CV.たかはし智秋)")]
    [InlineData("二人 (田所あずさ, 甲)", "二人 (CV.田所あずさ, CV.甲)")]
    [InlineData("二人 (田所あずさ, 乙)", "二人 (CV.田所あずさ, 乙)")]
    [InlineData("二人 (田所あずさ, 誰か)", "二人 (田所あずさ, 誰か)")]
    [InlineData("田所あずさ", "田所あずさ")]
    [InlineData("Team.Luna (近藤玲奈, 菅沼千紗)", "Team.Luna (近藤玲奈, 菅沼千紗)")]
    [InlineData("歌手 (from ユニット)", "歌手 (from ユニット)")]
    public void AddsTheMarkerOnlyToKnownVoiceActors(string value, string expected)
    {
        var actors = VoiceCredit.Actors([Candidate("最上静香 (CV.田所あずさ)"), Candidate("X (CV:甲、乙)"), Candidate("Y (誰か)")]);
        Assert.Equal(expected, VoiceCredit.Add(value, actors));
        Assert.Equal(expected, VoiceCredit.Add(expected, actors));
    }

    [Fact]
    public void ComparisonIgnoresTheMarkerOnlyWhenAskedAndOnlyForArtists()
    {
        const string with = "A (CV.甲, CV.乙)", without = "A (甲, 乙)";
        Assert.Equal(MetadataComparison.Key(MetadataField.TrackArtist, with, ignoreNameOrder: true, ignoreVoiceCredit: true),
            MetadataComparison.Key(MetadataField.TrackArtist, without, ignoreNameOrder: true, ignoreVoiceCredit: true));
        Assert.NotEqual(MetadataComparison.Key(MetadataField.TrackArtist, with), MetadataComparison.Key(MetadataField.TrackArtist, without));
        Assert.NotEqual(MetadataComparison.Key(MetadataField.TrackTitle, with, true, true), MetadataComparison.Key(MetadataField.TrackTitle, without, true, true));
    }
}
