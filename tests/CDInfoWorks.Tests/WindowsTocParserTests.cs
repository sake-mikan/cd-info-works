using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Platform.Windows.Discs;

namespace CDInfoWorks.Tests;

public sealed class WindowsTocParserTests
{
    // Binary MSF fixture encoded from MusicBrainz's published six-track CD example.
    internal static byte[] PublishedToc() => Convert.FromHexString(
        "003A01060012010000000200001202000003183F0012030000070A40" +
        "00120400000A151100120500000E0527001206000011350E0012AA0000150C3E");

    [Fact]
    public void PublishedMsfTocMapsToSignedLba()
    {
        var bytes = PublishedToc();
        var toc = WindowsTocParser.Parse(bytes, bytes.Length);
        Assert.Equal(new[] { 0, 15213, 32164, 46442, 63264, 80339 }, toc.Tracks.Select(t => t.StartLba));
        Assert.Equal(95312, toc.LeadOutLba);
        Assert.All(toc.Tracks, t => Assert.Equal(TrackKind.Audio, t.Kind));
    }

    [Fact]
    public void ControlBitsPreserveMixedModeAndAudioPreEmphasis()
    {
        var bytes = PublishedToc();
        bytes[5] = 0x11;
        bytes[45] = 0x15; // Data flag: bit 0 is not audio pre-emphasis on a data track.
        var toc = WindowsTocParser.Parse(bytes, bytes.Length);
        Assert.True(toc.Tracks[0].PreEmphasis);
        Assert.Equal(TrackKind.Data, toc.Tracks[5].Kind);
        Assert.False(toc.Tracks[5].PreEmphasis);
    }

    [Theory]
    [InlineData(0, 0, 0, -150)]
    [InlineData(0, 2, 0, 0)]
    [InlineData(3, 24, 63, 15213)]
    public void MsfUsesBinaryFramesAnd150FrameBias(byte minute, byte second, byte frame, int expected) =>
        Assert.Equal(expected, WindowsTocParser.MsfToLba(minute, second, frame));

    [Theory]
    [InlineData(0, 60, 0)]
    [InlineData(0, 0, 75)]
    public void InvalidMsfIsRejected(byte minute, byte second, byte frame) =>
        Assert.Throws<InvalidDataException>(() => WindowsTocParser.MsfToLba(minute, second, frame));

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(59)]
    [InlineData(61)]
    public void InvalidReturnedSizeIsRejected(int returned) =>
        Assert.Throws<InvalidDataException>(() => WindowsTocParser.Parse(PublishedToc(), returned));

    [Theory]
    [InlineData(0, 1)] // Declared length exceeds response.
    [InlineData(1, 57)] // Partial descriptor.
    [InlineData(2, 0)]
    [InlineData(3, 100)]
    [InlineData(3, 0)]
    [InlineData(6, 2)] // Missing first / duplicate second.
    [InlineData(14, 1)] // Duplicate first / missing second.
    [InlineData(54, 6)] // Missing lead-out.
    [InlineData(5, 0)] // Unsupported ADR.
    [InlineData(10, 60)]
    [InlineData(11, 75)]
    [InlineData(57, 0)] // Lead-out before last track.
    public void MalformedTocIsRejected(int index, byte value)
    {
        var bytes = PublishedToc();
        bytes[index] = value;
        Assert.Throws<InvalidDataException>(() => WindowsTocParser.Parse(bytes, bytes.Length));
    }

    [Fact]
    public void IgnoresBufferPaddingBeyondDeclaredResponse()
    {
        var bytes = new byte[804];
        PublishedToc().CopyTo(bytes, 0);
        Assert.Equal(6, WindowsTocParser.Parse(bytes, bytes.Length).Tracks.Length);
    }

    [Fact]
    public void FirstTrackNeedNotBeOne()
    {
        var bytes = Convert.FromHexString("0012030300100300000002000010AA0000010200");
        var toc = WindowsTocParser.Parse(bytes, bytes.Length);
        Assert.Equal(3, Assert.Single(toc.Tracks).Number);
        Assert.Equal(4500, toc.LeadOutLba);
    }

    [Fact]
    public void CdExtraUsesTheVerifiedFirstSessionLeadOutAndRejectsOtherMixedDiscs()
    {
        var toc = new DiscToc([new(1, 0, TrackKind.Audio, false), new(2, 15213, TrackKind.Audio, false),
            new(3, 46000, TrackKind.Data, false)], 53000);
        byte[] full = [0, 46, 1, 2,
            1, 0x10, 0, 1, 0, 0, 0, 0, 0, 2, 0,
            1, 0x10, 0, 2, 0, 0, 0, 0, 3, 24, 63,
            1, 0x10, 0, 0xA2, 0, 0, 0, 0, 6, 42, 51,
            2, 0x14, 0, 3, 0, 0, 0, 0, 10, 15, 25];
        var audio = Assert.IsType<DiscToc>(WindowsTocParser.ProjectCdExtra(toc, full));
        Assert.Equal(30051, audio.LeadOutLba);
        Assert.Equal(toc.Tracks.Take(2), audio.Tracks);
        full[37] = 1; // The data track belongs to the same session as the audio.
        Assert.Null(WindowsTocParser.ProjectCdExtra(toc, full));
        Assert.Null(WindowsTocParser.ProjectCdExtra(toc, full.AsSpan(0, 33)));
    }

    [Fact]
    public void QPositionRequiresValidCrcAndTheRequestedAddress()
    {
        var q = Convert.FromHexString("0102000000010000021809d7");
        var raw = q.SelectMany(value => Enumerable.Range(0, 8)
            .Select(bit => (byte)(((value >> (7 - bit)) & 1) << 6))).ToArray();
        Assert.Equal((2, 0), WindowsTocParser.ReadQPosition(raw, 18));
        Assert.Null(WindowsTocParser.ReadQPosition(raw, 19));
        raw[^1] ^= 0x40;
        Assert.Null(WindowsTocParser.ReadQPosition(raw, 18));
    }
}
