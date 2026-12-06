using System.ComponentModel;
using System.Buffers.Binary;
using System.Text;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using CDInfoWorks.Domain.Discs;
using Microsoft.Win32.SafeHandles;

namespace CDInfoWorks.Platform.Windows.Discs;

[SupportedOSPlatform("windows")]
internal sealed class NativeWindowsCdDeviceAccess : IWindowsCdDeviceAccess
{
    public IReadOnlyList<CdDrive> EnumerateDrives() => DriveInfo.GetDrives()
        .Where(d => d.DriveType == DriveType.CDRom)
        .Select(d => WindowsCdDriveService.NormalizeDrive(d.Name))
        .Order(StringComparer.Ordinal)
        .Select(Describe).ToArray();

    private static CdDrive Describe(string id)
    {
        using var handle = CreateFileW(@"\\.\" + id, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        var query = new byte[12]; // StorageDeviceProperty / PropertyStandardQuery
        var descriptor = new byte[1024];
        if (handle.IsInvalid || !DeviceIoControl(handle, 0x002D1400, query, query.Length,
                descriptor, descriptor.Length, out var length, IntPtr.Zero) || length is < 36 or > 1024)
            return new(new(id), id, null, null);

        string? ReadText(int field)
        {
            var offset = BinaryPrimitives.ReadInt32LittleEndian(descriptor.AsSpan(field));
            if (offset < 36 || offset >= length) return null;
            var lengthToNull = descriptor.AsSpan(offset, length - offset).IndexOf((byte)0);
            return lengthToNull > 0 ? Encoding.ASCII.GetString(descriptor, offset, lengthToNull).Trim() : null;
        }
        var vendor = ReadText(12);
        var model = ReadText(16);
        return new(new(id), string.Join(' ', new[] { id, vendor, model }.Where(s => !string.IsNullOrWhiteSpace(s))), vendor, model);
    }

    public byte[] ReadToc(string normalizedDrive, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var handle = OpenDrive(normalizedDrive);
        return ReadToc(handle, cancellationToken);
    }

    public DiscToc ReadDiscToc(string normalizedDrive, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var handle = OpenDrive(normalizedDrive);
        return ReadAudioToc(handle, token);
    }

    internal static void Eject(string normalizedDrive, DiscToc? expected, CancellationToken token)
    {
        using var handle = OpenDrive(normalizedDrive);
        if (expected is not null)
        {
            var current = ReadAudioToc(handle, token);
            if (current.LeadOutLba != expected.LeadOutLba || !current.Tracks.SequenceEqual(expected.Tracks))
                throw new InvalidDataException("The disc changed before ejection.");
        }
        token.ThrowIfCancellationRequested();
        const uint ejectMedia = 0x002D4808; // IOCTL_STORAGE_EJECT_MEDIA
        if (!DeviceIoControl(handle, ejectMedia, [], 0, [], 0, out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    internal static SafeFileHandle OpenDrive(string normalizedDrive, bool scsiRead = false)
    {
        var handle = CreateFileW(@"\\.\" + normalizedDrive, scsiRead ? 0xC0000000 : 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        var code = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw new Win32Exception(code);
    }

    internal static byte[] ReadToc(SafeFileHandle handle, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // CDROM_READ_TOC_EX: Format=TOC (0), Msf=1 (bit 7), SessionTrack=0.
        byte[] request = [0x80, 0, 0, 0];
        var buffer = new byte[WindowsTocParser.MaximumBufferSize];
        if (!DeviceIoControl(handle, 0x00024054, request, request.Length, buffer, buffer.Length, out var returned, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        cancellationToken.ThrowIfCancellationRequested();
        if (returned < 4 || returned > buffer.Length) throw new InvalidDataException("Invalid TOC response size.");
        return buffer[..returned];
    }

    internal static DiscToc ReadAudioToc(SafeFileHandle handle, CancellationToken token)
    {
        var bytes = ReadToc(handle, token);
        var toc = WindowsTocParser.Parse(bytes, bytes.Length);
        if (toc.Tracks[0].Kind != TrackKind.Audio || toc.Tracks[^1].Kind != TrackKind.Data) return toc;
        byte[] request = [0x82, 1, 0, 0]; // Full TOC, MSF addresses, starting with session 1
        var buffer = new byte[8192];
        var success = DeviceIoControl(handle, 0x00024054, request, request.Length, buffer, buffer.Length, out var returned, IntPtr.Zero);
        token.ThrowIfCancellationRequested();
        if (!success || returned < 4 || returned > buffer.Length) return toc;
        return WindowsTocParser.ProjectCdExtra(toc, buffer.AsSpan(0, returned)) ?? toc;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code,
        [In] byte[] input, int inputSize, [Out] byte[] output, int outputSize, out int returned, IntPtr overlapped);
}
