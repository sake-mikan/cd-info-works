using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using CDInfoWorks.Application.Abstractions;

namespace CDInfoWorks.Platform.Mac.Discs;

/// <summary>Reads CD sectors from /dev/rdiskN with Apple's DKIOCCDREAD ioctl (IOKit/storage/IOCDMediaBSDClient.h). It never writes.</summary>
[SupportedOSPlatform("macos")]
internal sealed class MacCdDevice : IDisposable
{
    // The parts of a sector to return, in this order.
    public const byte User = 0x10, C2 = 0x02, Subchannel = 0x01;
    public const int AudioBytes = 2352, C2Bytes = 294, SubchannelBytes = 96;

    private const int ReadOnlyNonBlocking = 0x4; // O_RDONLY | O_NONBLOCK
    private const nuint CdRead = 0xC0206460; // _IOWR('d', 96, dk_cd_read_t)
    private const byte CdDa = 1;
    private int descriptor;

    private MacCdDevice(int descriptor) => this.descriptor = descriptor;

    public static MacCdDevice Open(string path)
    {
        var fd = open(path, ReadOnlyNonBlocking);
        if (fd >= 0) return new(fd);
        var errno = Marshal.GetLastPInvokeError();
        throw new CdDriveException(Classify(errno), $"Could not open {path}.", errno);
    }

    /// <summary>Fills <paramref name="data"/> with whole sectors that contain only the requested areas.</summary>
    public void Read(int lba, byte areas, int sectorSize, Span<byte> data)
    {
        var buffer = new byte[data.Length];
        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            var request = new CdReadRequest
            {
                Offset = (ulong)lba * (ulong)sectorSize, // counted in sectors of the requested size
                SectorArea = areas, SectorType = CdDa, BufferLength = (uint)buffer.Length, Buffer = handle.AddrOfPinnedObject()
            };
            // ioctl is variadic. Apple silicon passes variadic arguments on the stack, after the eight argument registers.
            var result = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? ioctl_arm64(descriptor, CdRead, 0, 0, 0, 0, 0, 0, ref request)
                : ioctl(descriptor, CdRead, ref request);
            if (result < 0)
            {
                var errno = Marshal.GetLastPInvokeError();
                throw new CdDriveException(Classify(errno), "The drive could not read the disc.", errno);
            }
            if (request.BufferLength != buffer.Length)
                throw new CdDriveException(CdDriveError.IoFailure, "The drive returned a partial read.");
            buffer.CopyTo(data);
        }
        finally { handle.Free(); }
    }

    internal static CdDriveError Classify(int errno) => errno switch
    {
        2 or 6 => CdDriveError.NoMedia, // ENOENT, ENXIO: the device exists only while a disc is in the drive
        19 => CdDriveError.DriveNotFound, // ENODEV
        1 or 13 => CdDriveError.AccessDenied, // EPERM, EACCES
        16 => CdDriveError.Busy, // EBUSY
        60 => CdDriveError.Timeout, // ETIMEDOUT
        22 or 25 or 45 or 102 => CdDriveError.Unsupported, // EINVAL, ENOTTY, ENOTSUP, EOPNOTSUPP
        _ => CdDriveError.IoFailure
    };

    public void Dispose()
    {
        var fd = Interlocked.Exchange(ref descriptor, -1);
        if (fd >= 0) _ = close(fd);
    }

    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct CdReadRequest
    {
        [FieldOffset(0)] public ulong Offset;
        [FieldOffset(8)] public byte SectorArea;
        [FieldOffset(9)] public byte SectorType;
        [FieldOffset(20)] public uint BufferLength;
        [FieldOffset(24)] public IntPtr Buffer;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);
    [DllImport("libc", SetLastError = true)]
    private static extern int ioctl(int fd, nuint request, ref CdReadRequest argument);
    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static extern int ioctl_arm64(int fd, nuint request, nint x2, nint x3, nint x4, nint x5, nint x6, nint x7, ref CdReadRequest argument);
}
