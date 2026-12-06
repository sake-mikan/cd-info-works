using CDInfoWorks.Domain.Discs;

namespace CDInfoWorks.Tests;

public sealed class DiscTocTests
{
    [Fact]
    public void NullTrackIsRejected() =>
        Assert.Throws<ArgumentException>(() => new DiscToc([null!], 100));

    [Fact]
    public void NegativePregapAndMixedModeArePreserved()
    {
        var toc = new DiscToc([new(1, -150, TrackKind.Audio, true), new(2, 15000, TrackKind.Data, false)], 20000);
        Assert.Equal(-150, toc.Tracks[0].StartLba);
        Assert.True(toc.Tracks[0].PreEmphasis);
        Assert.Equal(TrackKind.Data, toc.Tracks[1].Kind);
    }

    [Fact]
    public void TocTakesSnapshotOfInput()
    {
        var tracks = new List<TocTrack> { new(1, 0, TrackKind.Audio, false) };
        var toc = new DiscToc(tracks, 15000);
        tracks.Clear();
        Assert.Single(toc.Tracks);
        Assert.Equal(15000, toc.LeadOutLba);
    }

    [Fact]
    public void EmptyTocIsRejected() => Assert.Throws<ArgumentException>(() => new DiscToc([], 100));

    [Theory]
    [InlineData(1, 100, 2, 100, 200)]
    [InlineData(1, 100, 3, 150, 200)]
    [InlineData(0, 100, 1, 150, 200)]
    public void InvalidTrackOrderIsRejected(int n1, int lba1, int n2, int lba2, int leadOut) =>
        Assert.Throws<ArgumentException>(() => new DiscToc(
            [new(n1, lba1, TrackKind.Audio, false), new(n2, lba2, TrackKind.Audio, false)], leadOut));

    [Fact]
    public void LeadOutMustFollowLastTrack() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new DiscToc([new(1, 100, TrackKind.Audio, false)], 100));
}
