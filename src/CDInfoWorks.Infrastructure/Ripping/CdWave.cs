using System.Buffers.Binary;
using System.Security.Cryptography;
using CDInfoWorks.Domain.Ripping;

namespace CDInfoWorks.Infrastructure.Ripping;

public static class CdWave
{
    public const int BytesPerSector = 2352;
    public const int FramesPerSector = 588;
    public const int BytesPerFrame = 4;
    public const int HeaderSize = 44;

    internal static FileStream OpenChecked(TrackReadResult track, int frames, CancellationToken token)
    {
        var file = File.OpenRead(track.PcmPath);
        try
        {
            var dataBytes = checked(frames * BytesPerFrame);
            if (track.Samples != frames)
                throw new InvalidDataException("WAV format or length does not match the rip.");
            var (offset, remaining) = FindPcm(file, dataBytes);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            while (remaining > 0)
            {
                token.ThrowIfCancellationRequested();
                var count = Math.Min(remaining, buffer.Length);
                file.ReadExactly(buffer.AsSpan(0, count));
                digest.AppendData(buffer, 0, count);
                remaining -= count;
            }
            if (!string.Equals(track.Sha256, Convert.ToHexString(digest.GetHashAndReset()), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("WAV data changed after extraction.");
            file.Position = offset;
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    internal static (long Offset, int Length) FindPcm(Stream wave, long? expectedBytes = null)
    {
        var riffEnd = ReadRiffEnd(wave);
        Span<byte> chunk = stackalloc byte[8];
        Span<byte> format = stackalloc byte[16];
        var foundFormat = false;
        long dataOffset = -1;
        var length = 0;
        var expectedFormat = Header(0);
        while (wave.Position < riffEnd)
        {
            wave.ReadExactly(chunk);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            var end = wave.Position + size + (size & 1);
            if (end > riffEnd) throw new InvalidDataException("Invalid WAV chunk length.");
            if (chunk[..4].SequenceEqual("fmt "u8))
            {
                if (foundFormat || size < 16) throw new InvalidDataException("Invalid WAV format chunk.");
                wave.ReadExactly(format);
                if (!format.SequenceEqual(expectedFormat.AsSpan(20, 16))) throw new InvalidDataException("WAV is not CD PCM.");
                foundFormat = true;
            }
            else if (chunk[..4].SequenceEqual("data"u8))
            {
                if (dataOffset >= 0 || size > int.MaxValue || size % BytesPerFrame != 0 ||
                    (expectedBytes is long expected && size != expected))
                    throw new InvalidDataException("Unexpected WAV sample length.");
                dataOffset = wave.Position;
                length = (int)size;
            }
            wave.Position = end;
        }
        if (!foundFormat || dataOffset < 0) throw new InvalidDataException("Required WAV chunks are missing.");
        wave.Position = dataOffset;
        return (dataOffset, length);
    }

    internal static void IncludeTrailingTags(Stream wave)
    {
        if (ReadRiffEnd(wave) == wave.Length) return;
        wave.Position = 4;
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(length, checked((uint)(wave.Length - 8)));
        wave.Write(length);
    }

    private static long ReadRiffEnd(Stream wave)
    {
        Span<byte> riff = stackalloc byte[12];
        wave.Position = 0;
        wave.ReadExactly(riff);
        var end = BinaryPrimitives.ReadUInt32LittleEndian(riff[4..]) + 8L;
        if (!riff[..4].SequenceEqual("RIFF"u8) || !riff[8..].SequenceEqual("WAVE"u8) || end < 12 || end > wave.Length)
            throw new InvalidDataException("Invalid WAV container.");
        if (end == wave.Length) return end;

        // Older tag edits may have appended metadata chunks without expanding the RIFF size.
        var position = wave.Position;
        wave.Position = end;
        Span<byte> chunk = stackalloc byte[8];
        Span<byte> signature = stackalloc byte[4];
        while (wave.Position < wave.Length)
        {
            wave.ReadExactly(chunk);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            var next = wave.Position + length + (length & 1);
            if (length < 4 || next > wave.Length) throw new InvalidDataException("Invalid trailing WAV chunk.");
            wave.ReadExactly(signature);
            var id3 = length >= 10 && (chunk[..4].SequenceEqual("id3 "u8) || chunk[..4].SequenceEqual("ID3 "u8)) &&
                signature[..3].SequenceEqual("ID3"u8);
            var info = chunk[..4].SequenceEqual("LIST"u8) && signature.SequenceEqual("INFO"u8);
            if (!id3 && !info) throw new InvalidDataException("Unrecognized data after the WAV container.");
            wave.Position = next;
        }
        wave.Position = position;
        return end;
    }

    public static byte[] Header(int dataBytes)
    {
        if (dataBytes < 0 || dataBytes % BytesPerFrame != 0) throw new ArgumentOutOfRangeException(nameof(dataBytes));
        var header = new byte[HeaderSize];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), checked(dataBytes + 36));
        "WAVEfmt "u8.CopyTo(header.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(22), 2);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), 44100);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), 176400);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(32), BytesPerFrame);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(34), 16);
        "data"u8.CopyTo(header.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(40), dataBytes);
        return header;
    }
}
