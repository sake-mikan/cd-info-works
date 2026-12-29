using System.Runtime.Versioning;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Platform.Windows.Discs;

namespace CDInfoWorks.Platform.Mac.Discs;

/// <summary>Reads CD-DA through macOS, with the same C2 and subchannel options as the Windows and Linux sources.</summary>
[SupportedOSPlatform("macos")]
public sealed class MacCdAudioSource : ICdAudioSource
{
    private const int MaximumSectorsPerRead = 24; // under 64 KiB, as on Linux
    private readonly MacCdDriveService drives;

    public MacCdAudioSource() : this(new()) { }
    internal MacCdAudioSource(MacCdDriveService drives) => this.drives = drives;

    public ICdAudioSession Open(DriveId drive, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new Session(MacCdDevice.Open("/dev/r" + drives.Disc(drive, cancellationToken).BsdName), drives, drive);
    }

    private sealed class Session(MacCdDevice device, MacCdDriveService drives, DriveId drive) : ICdAudioSession
    {
        private bool c2Works, c2Missing;

        public DiscToc ReadToc(CancellationToken cancellationToken) => drives.ReadToc(drive, cancellationToken);

        public void ReadSectors(int startLba, Span<byte> destination, CancellationToken cancellationToken)
        {
            if (destination.Length == 0 || destination.Length % MacCdDevice.AudioBytes != 0)
                throw new ArgumentException("Read requires whole audio sectors.", nameof(destination));
            Read(startLba, MacCdDevice.User, MacCdDevice.AudioBytes, destination, cancellationToken);
        }

        public bool TryReadWithC2(int startLba, Span<byte> destination, Span<bool> suspectSectors, CancellationToken token)
        {
            const int stride = MacCdDevice.AudioBytes + MacCdDevice.C2Bytes;
            var count = destination.Length / MacCdDevice.AudioBytes;
            if (count == 0 || destination.Length % MacCdDevice.AudioBytes != 0 || suspectSectors.Length != count)
                throw new ArgumentException("C2 flags require one entry per sector.");
            if (c2Missing) return false;
            var raw = new byte[count * stride];
            try { Read(startLba, MacCdDevice.User | MacCdDevice.C2, stride, raw, token); }
            catch (CdDriveException) when (!c2Works)
            {
                // macOS reports a refused request as a plain read error. If the same sectors read without C2, the drive lacks it.
                Read(startLba, MacCdDevice.User, MacCdDevice.AudioBytes, destination, token);
                c2Missing = true;
                return false;
            }
            c2Works = true;
            for (var i = 0; i < count; i++)
            {
                var sector = raw.AsSpan(i * stride, stride);
                sector[..MacCdDevice.AudioBytes].CopyTo(destination[(i * MacCdDevice.AudioBytes)..]);
                suspectSectors[i] = sector[MacCdDevice.AudioBytes..].ContainsAnyExcept((byte)0);
            }
            return true;
        }

        public (int Track, int Index)? ReadTrackIndex(int lba, CancellationToken token)
        {
            if (lba < 0) return null;
            try
            {
                var raw = new byte[MacCdDevice.AudioBytes + MacCdDevice.SubchannelBytes];
                Read(lba, MacCdDevice.User | MacCdDevice.Subchannel, raw.Length, raw, token);
                return WindowsTocParser.ReadQPosition(raw.AsSpan(MacCdDevice.AudioBytes), lba);
            }
            catch (IOException) when (!token.IsCancellationRequested) { return null; }
        }

        // TryReadDiscEdge keeps its default: macOS only addresses sectors between LBA 0 and the lead-out.

        private void Read(int startLba, byte areas, int stride, Span<byte> output, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(startLba);
            for (var done = 0; done < output.Length / stride;)
            {
                token.ThrowIfCancellationRequested();
                var count = Math.Min(MaximumSectorsPerRead, output.Length / stride - done);
                device.Read(startLba + done, areas, stride, output.Slice(done * stride, count * stride));
                done += count;
            }
            token.ThrowIfCancellationRequested();
        }

        public void Dispose() => device.Dispose();
    }
}
