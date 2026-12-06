using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Platform.Windows.Discs;

namespace CDInfoWorks.Tests;

public sealed class DiscIdentifierTests
{
    [Fact]
    public void PublishedMusicBrainzVectorMatches()
    {
        var bytes = WindowsTocParserTests.PublishedToc();
        var toc = WindowsTocParser.Parse(bytes, bytes.Length);
        // https://musicbrainz.org/doc/Disc_ID_Calculation
        Assert.Equal("49HHV7Eb8UKF3aQiNmu1GR8vKTY-", DiscIdentifiers.MusicBrainz(toc));
        // Independently hand-calculated: digit sum 52, seconds 1272-2=1270, tracks 6.
        Assert.Equal("3404f606", DiscIdentifiers.Freedb(toc));
        Assert.Equal("https://musicbrainz.org/cdtoc/attach?toc=1+6+95462+150+15363+32314+46592+63414+80489",
            DiscIdentifiers.MusicBrainzSubmissionUri(toc).OriginalString);
    }

    [Fact]
    public void FreedbTruncatesTimestampsBeforeSubtracting()
    {
        // Absolute offsets 224 and 300: 4-2=2 seconds, whereas (300-224)/75=1.
        var toc = new DiscToc([new(1, 74, TrackKind.Audio, false)], 150);
        Assert.Equal("02000201", DiscIdentifiers.Freedb(toc));
    }

    [Fact]
    public void NonOneFirstTrackUsesActualMusicBrainzSlot()
    {
        var toc = new DiscToc([new(3, 0, TrackKind.Audio, false), new(4, 15000, TrackKind.Audio, false)], 30000);
        // Independent PowerShell SHA-1 of 0304 + 100 X8 offsets, populated at indices 0,3,4.
        Assert.Equal("y4kH2VdVpDc53yRTtZv5FU5PesQ-", DiscIdentifiers.MusicBrainz(toc));
        Assert.Throws<NotSupportedException>(() => DiscIdentifiers.Freedb(toc));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DataAndMixedModeAreNotSilentlyAssignedAudioIds(bool mixed)
    {
        var toc = new DiscToc([new(1, 0, mixed ? TrackKind.Audio : TrackKind.Data, false),
            new(2, 15000, TrackKind.Data, false)], 30000);
        Assert.Throws<NotSupportedException>(() => DiscIdentifiers.MusicBrainz(toc));
        Assert.Throws<NotSupportedException>(() => DiscIdentifiers.Freedb(toc));
        Assert.Throws<NotSupportedException>(() => DiscIdentifiers.MusicBrainzSubmissionUri(toc));
    }

    [Fact]
    public void All99TracksFitWithoutDroppingLastTrack()
    {
        var tracks = Enumerable.Range(1, 99).Select(n => new TocTrack(n, (n - 1) * 75, TrackKind.Audio, false)).ToArray();
        var original = DiscIdentifiers.MusicBrainz(new DiscToc(tracks, 7500));
        tracks[^1] = tracks[^1] with { StartLba = tracks[^1].StartLba + 1 };
        Assert.NotEqual(original, DiscIdentifiers.MusicBrainz(new DiscToc(tracks, 7500)));
        Assert.Equal(28, original.Length);
    }

    [Theory]
    [InlineData(-151, 100)]
    [InlineData(0, int.MaxValue)]
    public void UnrepresentableOffsetsAreRejected(int start, int end)
    {
        var toc = new DiscToc([new(1, start, TrackKind.Audio, false)], end);
        Assert.Throws<ArgumentOutOfRangeException>(() => DiscIdentifiers.MusicBrainz(toc));
    }
}
