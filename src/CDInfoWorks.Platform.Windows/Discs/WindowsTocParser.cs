using System.Buffers.Binary;
using CDInfoWorks.Domain.Discs;

namespace CDInfoWorks.Platform.Windows.Discs;

/// <summary>Parses CDROM_TOC returned with MSF addressing. No device access.</summary>
public static class WindowsTocParser
{
    public const int MaximumBufferSize = 804;

    public static DiscToc Parse(ReadOnlySpan<byte> buffer, int bytesReturned)
    {
        if (bytesReturned < 4 || bytesReturned > buffer.Length)
            throw new InvalidDataException("Invalid returned TOC size.");
        var data = buffer[..bytesReturned];
        var first = data[2];
        var last = data[3];
        if (first < 1 || last > 99 || first > last)
            throw new InvalidDataException("Invalid first/last track number.");
        var count = last - first + 1;
        var expectedSize = 4 + (count + 1) * 8;
        var declaredSize = BinaryPrimitives.ReadUInt16BigEndian(data) + 2;
        if (declaredSize != expectedSize || declaredSize > bytesReturned)
            throw new InvalidDataException("Truncated or inconsistent TOC length.");

        var tracks = new TocTrack[count];
        var leadOut = 0;
        for (var i = 0; i <= count; i++)
        {
            var entry = data.Slice(4 + i * 8, 8);
            var expectedTrack = i == count ? 0xAA : first + i;
            if (entry[2] != expectedTrack || (entry[1] >> 4) != 1)
                throw new InvalidDataException("Missing, duplicate, unordered or unsupported TOC descriptor.");
            var lba = MsfToLba(entry[5], entry[6], entry[7]);
            if (i == count) { leadOut = lba; continue; }
            var isData = (entry[1] & 4) != 0;
            tracks[i] = new TocTrack(entry[2], lba, isData ? TrackKind.Data : TrackKind.Audio,
                !isData && (entry[1] & 1) != 0);
        }
        try { return new DiscToc(tracks, leadOut); }
        catch (ArgumentException ex) { throw new InvalidDataException("Invalid TOC addresses.", ex); }
    }

    public static int MsfToLba(byte minute, byte second, byte frame)
    {
        if (second >= 60 || frame >= 75)
            throw new InvalidDataException("Invalid binary MSF address.");
        return (minute * 60 + second) * 75 + frame - 150;
    }

    public static DiscToc? ProjectCdExtra(DiscToc toc, ReadOnlySpan<byte> fullToc)
    {
        var audio = toc.Tracks.TakeWhile(track => track.Kind == TrackKind.Audio).ToArray();
        if (audio.Length == 0 || audio[0].Number != 1 || audio.Length == toc.Tracks.Length ||
            toc.Tracks.Skip(audio.Length).Any(track => track.Kind != TrackKind.Data) ||
            fullToc.Length < 4 || (fullToc.Length - 4) % 11 != 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(fullToc) + 2 != fullToc.Length || fullToc[2] != 1 || fullToc[3] <= 1)
            return null;
        var binary = CheckLayout(toc, fullToc, audio.Length, bcd: false);
        var bcd = CheckLayout(toc, fullToc, audio.Length, bcd: true);
        if (binary is int first && bcd is int second && first != second) return null;
        return (binary ?? bcd) is int leadOut ? new DiscToc(audio, leadOut) : null;
    }

    private static int? CheckLayout(DiscToc toc, ReadOnlySpan<byte> table, int audioCount, bool bcd)
    {
        var seenTracks = new bool[toc.Tracks.Length];
        int? leadOut = null;
        for (var offset = 4; offset < table.Length; offset += 11)
        {
            var entry = table.Slice(offset, 11);
            if ((entry[1] >> 4) != 1) continue;
            if (entry[3] == 0xA2 && entry[0] == 1)
            {
                var lba = ReadAddress(entry[8..11], bcd);
                if (lba is null || leadOut is int previous && previous != lba) return null;
                leadOut = lba;
                continue;
            }
            var number = bcd ? Bcd(entry[3]) : entry[3];
            if (number < 1 || number > seenTracks.Length) continue;
            var track = toc.Tracks[number - 1];
            if (((entry[1] & 4) == 0) != (track.Kind == TrackKind.Audio) ||
                (entry[0] == 1) != (track.Kind == TrackKind.Audio) ||
                entry[0] == 0 || entry[0] > table[3] || ReadAddress(entry[8..11], bcd) != track.StartLba)
                return null;
            seenTracks[number - 1] = true;
        }
        return seenTracks.All(seen => seen) && leadOut > toc.Tracks[audioCount - 1].StartLba &&
            leadOut < toc.Tracks[audioCount].StartLba ? leadOut : null;
    }

    public static (int Track, int Index)? ReadQPosition(ReadOnlySpan<byte> rawSubcode, int lba)
    {
        if (rawSubcode.Length != 96) return null;
        Span<byte> q = stackalloc byte[12];
        for (var i = 0; i < q.Length; i++)
        {
            byte value = 0;
            foreach (var symbol in rawSubcode.Slice(i * 8, 8))
                value = (byte)((value << 1) | ((symbol >> 6) & 1));
            q[i] = value;
        }
        if ((q[0] & 15) != 1 || (q[0] & 0x40) != 0 || q[6] != 0 || ReadAddress(q[7..10], bcd: true) != lba)
            return null;
        ushort crc = 0;
        foreach (var value in q[..10])
        {
            crc ^= (ushort)(value << 8);
            for (var bit = 0; bit < 8; bit++)
                crc = (ushort)((crc << 1) ^ ((crc & 0x8000) != 0 ? 0x1021 : 0));
        }
        var track = Bcd(q[1]);
        var index = Bcd(q[2]);
        return (ushort)~crc == BinaryPrimitives.ReadUInt16BigEndian(q[10..]) && track is >= 1 and <= 99 && index >= 0
            ? (track, index) : null;
    }

    private static int? ReadAddress(ReadOnlySpan<byte> msf, bool bcd)
    {
        var minute = bcd ? Bcd(msf[0]) : msf[0];
        var second = bcd ? Bcd(msf[1]) : msf[1];
        var frame = bcd ? Bcd(msf[2]) : msf[2];
        return minute >= 0 && second is >= 0 and < 60 && frame is >= 0 and < 75
            ? (minute * 60 + second) * 75 + frame - 150 : null;
    }

    private static int Bcd(byte value) => (value >> 4) < 10 && (value & 15) < 10
        ? (value >> 4) * 10 + (value & 15) : -1;
}
