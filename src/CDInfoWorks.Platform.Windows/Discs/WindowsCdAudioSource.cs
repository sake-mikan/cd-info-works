using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Discs;
using Microsoft.Win32.SafeHandles;

namespace CDInfoWorks.Platform.Windows.Discs;

[SupportedOSPlatform("windows")]
public sealed class WindowsCdAudioSource : ICdAudioSource
{
    private const int C2PointerBytes = 294; // one bit for each of the 2352 audio bytes

    /// <summary>True when a C2 pointer bit is set in the 296-byte C2 area that follows a raw audio sector.</summary>
    /// <remarks>
    /// Only the 294 pointer bytes mark bad audio bytes. The two bytes after them (a block error byte and padding)
    /// are not consistent across drives: an HL-DT-ST GP68N returned 0x20 in the last byte of every sector of a
    /// clean disc, with all pointer bits clear, which made every read look damaged.
    /// </remarks>
    public static bool HasC2Error(ReadOnlySpan<byte> c2Area) => c2Area[..C2PointerBytes].ContainsAnyExcept((byte)0);

    public ICdAudioSession Open(DriveId drive, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = WindowsCdDriveService.NormalizeDrive(drive.Value);
        if (!new NativeWindowsCdDeviceAccess().EnumerateDrives().Any(d => d.Id.Value == id))
            throw new CdDriveException(CdDriveError.DriveNotFound, "The selected optical drive is unavailable.");
        try { return new Session(NativeWindowsCdDeviceAccess.OpenDrive(id), id); }
        catch (Win32Exception ex) { throw Error(ex.NativeErrorCode); }
    }

    private sealed class Session(SafeFileHandle handle, string drive) : ICdAudioSession
    {
        private const int AudioBytes = 2352;
        private SafeFileHandle? passThrough;

        public DiscToc ReadToc(CancellationToken cancellationToken)
        {
            try { return NativeWindowsCdDeviceAccess.ReadAudioToc(handle, cancellationToken); }
            catch (Win32Exception ex) { throw Error(ex.NativeErrorCode); }
        }

        public void ReadSectors(int startLba, Span<byte> destination, CancellationToken cancellationToken)
        {
            if (destination.Length == 0 || destination.Length % AudioBytes != 0)
                throw new ArgumentException("Read requires whole audio sectors.", nameof(destination));
            ReadRaw(startLba, destination.Length / AudioBytes, 2, AudioBytes, cancellationToken).AsSpan().CopyTo(destination);
        }

        public bool TryReadWithC2(int startLba, Span<byte> destination, Span<bool> suspectSectors, CancellationToken token)
        {
            const int c2Bytes = 296; // CD_RAW_READ_C2_SIZE in the Windows SDK
            const int stride = AudioBytes + c2Bytes;
            var count = destination.Length / AudioBytes;
            if (count == 0 || destination.Length % AudioBytes != 0 || suspectSectors.Length != count)
                throw new ArgumentException("C2 flags require one entry per sector.");
            byte[] raw;
            try { raw = ReadRaw(startLba, count, 4, stride, token); }
            catch (CdDriveException ex) when (ex.NativeErrorCode is 1 or 5 or 50 or 87) { return false; }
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
                var raw = ReadRaw(lba, 1, 5, AudioBytes + 96, token);
                return WindowsTocParser.ReadQPosition(raw.AsSpan(AudioBytes), lba);
            }
            catch (IOException) when (!token.IsCancellationRequested) { return null; }
        }

        public bool TryReadDiscEdge(int startLba, Span<byte> destination, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var count = destination.Length / AudioBytes;
            if (count is < 1 or > 6 || startLba < -150 || destination.Length % AudioBytes != 0)
                return false;
            if (passThrough is null)
            {
                try { passThrough = NativeWindowsCdDeviceAccess.OpenDrive(drive, scsiRead: true); }
                catch (Win32Exception) when (!token.IsCancellationRequested) { return false; }
            }
            return WindowsCdMmc.ReadEdge(passThrough, startLba, count, destination, token);
        }

        private byte[] ReadRaw(int startLba, int sectors, int mode, int stride, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (startLba < 0 || sectors <= 0)
                throw new ArgumentException("A raw read requires a nonnegative LBA and a positive sector count.");
            const uint ioctlCdromRawRead = 0x0002403E;
            var input = new byte[16]; // RAW_READ_INFO
            BinaryPrimitives.WriteInt64LittleEndian(input, startLba * 2048L);
            BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(8), sectors);
            BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(12), mode);
            var output = new byte[sectors * stride];
            if (!DeviceIoControl(handle, ioctlCdromRawRead, input, input.Length, output, output.Length,
                out var bytesReturned, IntPtr.Zero))
                throw Error(Marshal.GetLastWin32Error());
            if (bytesReturned != output.Length) throw new IOException("The drive returned a partial audio read.");
            token.ThrowIfCancellationRequested();
            return output;
        }

        public void Dispose()
        {
            passThrough?.Dispose();
            handle.Dispose();
        }
    }

    private static CdDriveException Error(int code) =>
        new(WindowsCdDriveService.ClassifyError(code), "Windows optical audio read failed.", code);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, [In] byte[] input,
        int inputSize, [Out] byte[] output, int outputSize, out int returned, IntPtr overlapped);
}
