using System.Collections.Immutable;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Exporting;
using CDInfoWorks.Infrastructure.Metadata;

namespace CDInfoWorks.Tests;

public sealed class MusicCenterTagTransferTests
{
    [Fact]
    public void PreRipCandidateUsesTocOrderAndProjectsSortTagsOnlyForMatchingNames()
    {
        var toc = new DiscToc([new(1, 0, TrackKind.Audio, false), new(2, 13500, TrackKind.Audio, false)], 27000);
        var cover = new AudioTagImage([0xff, 0xd8, 0xff, 0xe0], "image/jpeg");
        var first = File("source/z.flac", 1, 180) with
        {
            Fields = [Field(AudioTagField.Track, "1"), Field(AudioTagField.Album, "作品"), Field(AudioTagField.AlbumSort, "さくひん"),
                Field(AudioTagField.Title, "曲名"), Field(AudioTagField.TitleSort, "きょくめい")],
            Cover = cover
        };
        var second = File("source/a.flac", 2, 181);
        var candidate = MusicCenterDiscMetadata.Create(toc, [second, first], "fixture");
        Assert.Equal(MetadataProviderIds.MusicCenter, candidate.Source.ProviderId);
        Assert.Equal(MetadataMatchKind.FuzzyToc, candidate.MatchKind);
        Assert.Equal(cover, candidate.EmbeddedCover);
        Assert.Equal(new[] { 1, 2 }, candidate.Release!.Tracks.Select(track => track.Position));
        var selections = candidate.Fields.ToImmutableDictionary(pair => pair.Key,
            pair => new FieldSelection(pair.Value, ValueOrigin.Provider, candidate.Id));
        ConfirmedMetadata.Confirm(new([candidate], selections), true, DateTimeOffset.UtcNow);
        var tags = FfmpegAlbumExporter.BuildTags(selections, [candidate], 1, 2);
        Assert.Equal("さくひん", tags["albumsort"]);
        Assert.Contains(AudioTagEditor.ProjectFields(null, tags), tag => tag.Field == AudioTagField.TitleSort && tag.Values.Single() == "きょくめい");
        var changed = selections.SetItem(new(MetadataField.TrackTitle, 1), new("別の曲名", ValueOrigin.User, null));
        Assert.DoesNotContain("titlesort", FfmpegAlbumExporter.BuildTags(changed, [candidate], 1, 2).Keys);
        Assert.Equal(TagTransferFailure.UnmatchedTrack, Assert.Throws<TagTransferException>(() =>
            MusicCenterDiscMetadata.Create(toc, [first, second with { Duration = TimeSpan.FromSeconds(185) }], "fixture")).Failure);
        Assert.Equal(TagTransferFailure.TrackCount, Assert.Throws<TagTransferException>(() =>
            MusicCenterDiscMetadata.Create(toc, [first], "fixture")).Failure);
    }

    [Fact]
    public void MatchesTheRipMapTrackAndCopiesOnlyUserMetadataAndFrontCover()
    {
        var cover = new AudioTagImage([0xff, 0xd8, 0xff, 0xe0], "image/jpeg");
        var sony = File("source/track10.flac", 2, 180) with
        {
            Fields = [Field(AudioTagField.Track, "2"), Field(AudioTagField.TitleSort, "ヨミ"), Field(AudioTagField.Genre, "Rock"),
                new(null, "replaygain_track_gain", ["-3 dB"]), new(null, "CATALOGNUMBER", ["DS-123"])],
            Cover = cover
        };
        var dest = File("target/first.m4a", null, 181);
        var plan = Assert.Single(MusicCenterTagTransfer.Plan([File("source/track1.flac", 1, 180), sony], [new(dest, 2)], true));
        Assert.Equal(sony.Path, plan.SourcePath);
        Assert.Equal(dest.Path, plan.TargetPath);
        Assert.Equal(cover, plan.Change.Cover);
        Assert.True(plan.Change.ReplaceCover);
        Assert.Contains(plan.Change.Fields, field => field.Field == AudioTagField.TitleSort && field.Values.Single() == "ヨミ");
        Assert.Contains(plan.Change.Fields, field => field.Field == AudioTagField.Genre && field.Values.Single() == "ロック");
        Assert.DoesNotContain(plan.Change.Fields, field => field.Field == AudioTagField.Track || field.Name.Contains("replaygain"));
    }

    [Fact]
    public void RejectsMissingWrongDurationAndAmbiguousTracksBeforeWrites()
    {
        var dest = File("target/song.m4a", 1, 180);
        var src = File("source/song.flac", 1, 180);
        Assert.Equal(TagTransferFailure.UnmatchedTrack, Assert.Throws<TagTransferException>(() => MusicCenterTagTransfer.Plan(
            [src with { Duration = TimeSpan.FromSeconds(184) }], [new(dest, 1)], false)).Failure);
        Assert.Equal(TagTransferFailure.AmbiguousTrack, Assert.Throws<TagTransferException>(() => MusicCenterTagTransfer.Plan(
            [src, src with { Path = "source/duplicate.flac" }], [new(dest, 1)], false)).Failure);
        Assert.Equal(TagTransferFailure.SameFile, Assert.Throws<TagTransferException>(() => MusicCenterTagTransfer.Plan(
            [dest], [new(dest, 1)], false)).Failure);
    }

    private static AudioFileTags File(string path, int? track, int seconds) => new(path, new(1, default, default),
        track is int number ? [Field(AudioTagField.Track, number.ToString(System.Globalization.CultureInfo.InvariantCulture))] : [], null)
        { Duration = TimeSpan.FromSeconds(seconds) };

    private static AudioTagFieldValue Field(AudioTagField field, string value) => new(field, field.ToString(), [value]);
}
