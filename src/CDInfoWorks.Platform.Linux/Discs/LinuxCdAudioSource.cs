using System.Buffers.Binary;
using System.Runtime.Versioning;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Platform.Windows.Discs;

namespace CDInfoWorks.Platform.Linux.Discs;

/// <summary>Reads CD-DA with MMC READ CD over SG_IO, with the same C2 and subchannel options as the Windows source.</summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxCdAudioSource : ICdAudioSource
{
    private const int AudioBytes = 2352;
    private const int C2Bytes = 296; // C2 pointers plus the block error byte and padding
    private const int SubchannelBytes = 96;
    // Kept under 64 KiB a command: some USB bridges and older kernels refuse larger SG_IO transfers.
    private const int MaximumSectorsPerCommand = 24;

    /// <summary>Only the first 294 bytes are C2 pointers; the rest varies by drive (see <c>WindowsCdAudioSource.HasC2Error</c>).</summary>
    internal static bool HasC2Error(ReadOnlySpan<byte> c2Area) => c2Area[..294].ContainsAnyExcept((byte)0);

    public ICdAudioSession Open(DriveId drive, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new Session(new LinuxCdDriveService().OpenKnown(drive));
    }

    internal static byte[] ReadCdCommand(int lba, int count, bool c2, bool subchannel)
    {
        var command = new byte[12];
        command[0] = 0xBE; // READ CD
        command[1] = 0x04; // expected sector type: CD-DA
        BinaryPrimitives.WriteInt32BigEndian(command.AsSpan(2), lba);
        command[6] = (byte)(count >> 16);
        command[7] = (byte)(count >> 8);
        command[8] = (byte)count;
        command[9] = (byte)(0x10 | (c2 ? 0x04 : 0)); // user data, and C2 pointers with the block error byte
        command[10] = (byte)(subchannel ? 0x01 : 0); // raw P-W subchannel
        return command;
    }

    internal static byte[] ReadCdMsfCommand(int lba, int count)
    {
        var command = new byte[12];
        command[0] = 0xB9; // READ CD MSF, which also reaches the lead-in side of LBA 0
        command[1] = 0x04;
        WriteMsf(command.AsSpan(3, 3), lba);
        WriteMsf(command.AsSpan(6, 3), lba + count);
        command[9] = 0x10;
        return command;
    }

    private static void WriteMsf(Span<byte> target, int lba)
    {
        var frames = lba + 150;
        target[0] = (byte)(frames / 4500);
        target[1] = (byte)(frames / 75 % 60);
        target[2] = (byte)(frames % 75);
    }

    private sealed class Session(LinuxScsi scsi) : ICdAudioSession
    {
        public DiscToc ReadToc(CancellationToken cancellationToken) => LinuxCdDriveService.ReadAudioToc(scsi, cancellationToken);

        public void ReadSectors(int startLba, Span<byte> destination, CancellationToken cancellationToken)
        {
            if (destination.Length == 0 || destination.Length % AudioBytes != 0)
                throw new ArgumentException("Read requires whole audio sectors.", nameof(destination));
            ReadRaw(startLba, destination.Length / AudioBytes, false, false, AudioBytes, cancellationToken).CopyTo(destination);
        }

        public bool TryReadWithC2(int startLba, Span<byte> destination, Span<bool> suspectSectors, CancellationToken token)
        {
            const int stride = AudioBytes + C2Bytes;
            var count = destination.Length / AudioBytes;
            if (count == 0 || destination.Length % AudioBytes != 0 || suspectSectors.Length != count)
                throw new ArgumentException("C2 flags require one entry per sector.");
            byte[] raw;
            try { raw = ReadRaw(startLba, count, true, false, stride, token); }
            catch (CdDriveException ex) when (ex.Error == CdDriveError.Unsupported) { return false; }
            for (var i = 0; i < count; i++)
            {
                var sector = raw.AsSpan(i * stride, stride);
                sector[..AudioBytes].CopyTo(destination[(i * AudioBytes)..]);
                suspectSectors[i] = HasC2Error(sector[AudioBytes..]);
            }
            return true;
        }

        public (int Track, int Index)? ReadTrackIndex(int lba, CancellationToken token)
        {
            if (lba < 0) return null;
            try
            {
                var raw = ReadRaw(lba, 1, false, true, AudioBytes + SubchannelBytes, token);
                return WindowsTocParser.ReadQPosition(raw.AsSpan(AudioBytes), lba);
            }
            catch (IOException) when (!token.IsCancellationRequested) { return null; }
        }

        public bool TryReadDiscEdge(int startLba, Span<byte> destination, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var count = destination.Length / AudioBytes;
            if (count is < 1 or > 6 || startLba < -150 || destination.Length % AudioBytes != 0) return false;
            try { return scsi.Read(ReadCdMsfCommand(startLba, count), destination, out var read) is null && read == destination.Length; }
            catch (CdDriveException) when (!token.IsCancellationRequested) { return false; }
        }

        private byte[] ReadRaw(int startLba, int sectors, bool c2, bool subchannel, int stride, CancellationToken token)
        {
            if (startLba < 0 || sectors <= 0)
                throw new ArgumentException("A raw read requires a nonnegative LBA and a positive sector count.");
            var output = new byte[sectors * stride];
            for (var done = 0; done < sectors;)
            {
                token.ThrowIfCancellationRequested();
                var count = Math.Min(MaximumSectorsPerCommand, sectors - done);
                scsi.ReadAll(ReadCdCommand(startLba + done, count, c2, subchannel), output.AsSpan(done * stride, count * stride));
                done += count;
            }
            token.ThrowIfCancellationRequested();
            return output;
        }

        public void Dispose() => scsi.Dispose();
    }
}
