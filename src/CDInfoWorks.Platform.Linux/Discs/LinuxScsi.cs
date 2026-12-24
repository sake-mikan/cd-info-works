using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using CDInfoWorks.Application.Abstractions;

namespace CDInfoWorks.Platform.Linux.Discs;

/// <summary>Sends MMC commands to a /dev/sr* device with the SG_IO ioctl. The user needs read access (usually the cdrom group).</summary>
[SupportedOSPlatform("linux")]
internal sealed class LinuxScsi : IDisposable
{
    private const int ReadOnlyNonBlocking = 0x800; // O_RDONLY | O_NONBLOCK
    private const nuint SgIo = 0x2285;
    private const nuint CdromEject = 0x5309;
    private const nuint CdromLockDoor = 0x5329;
    private const int FromDevice = -3; // SG_DXFER_FROM_DEV
    private const int SenseSize = 32;
    private int descriptor;

    private LinuxScsi(int descriptor) => this.descriptor = descriptor;

    public static LinuxScsi Open(string device)
    {
        var fd = open(device, ReadOnlyNonBlocking);
        if (fd >= 0) return new(fd);
        var errno = Marshal.GetLastPInvokeError();
        throw new CdDriveException(Classify(errno), $"Could not open {device}.", errno);
    }

    /// <summary>Runs one command that reads up to <paramref name="data"/>.Length bytes.</summary>
    /// <returns>Null when the drive accepted it; otherwise the sense key, ASC and ASCQ it reported.</returns>
    public (byte Key, byte Asc, byte Ascq)? Read(ReadOnlySpan<byte> command, Span<byte> data, out int transferred,
        int timeoutMilliseconds = 30_000)
    {
        transferred = 0;
        var cdb = command.ToArray();
        var sense = new byte[SenseSize];
        var buffer = new byte[data.Length];
        var cdbHandle = GCHandle.Alloc(cdb, GCHandleType.Pinned);
        var senseHandle = GCHandle.Alloc(sense, GCHandleType.Pinned);
        var dataHandle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            var header = new SgIoHeader
            {
                InterfaceId = 'S', DxferDirection = FromDevice, CmdLen = (byte)cdb.Length, MxSbLen = SenseSize,
                DxferLen = (uint)buffer.Length, Dxferp = dataHandle.AddrOfPinnedObject(), Cmdp = cdbHandle.AddrOfPinnedObject(),
                Sbp = senseHandle.AddrOfPinnedObject(), Timeout = (uint)timeoutMilliseconds
            };
            if (ioctl(descriptor, SgIo, ref header) < 0)
            {
                var errno = Marshal.GetLastPInvokeError();
                throw new CdDriveException(Classify(errno), "The SCSI command failed.", errno);
            }
            if (header.HostStatus != 0 || header.DriverStatus is not (0 or 8)) // DRIVER_SENSE (8) comes with a check condition.
                throw new CdDriveException(CdDriveError.IoFailure, "The drive did not answer.", header.HostStatus << 16 | header.DriverStatus);
            if (header.Status != 0)
            {
                var length = Math.Min((int)header.SbLenWr, SenseSize);
                return length >= 14 ? ((byte)(sense[2] & 0x0F), sense[12], sense[13]) : ((byte)0x0B, (byte)0, (byte)0);
            }
            transferred = Math.Clamp(buffer.Length - header.Resid, 0, buffer.Length);
            buffer.AsSpan(0, transferred).CopyTo(data);
            return null;
        }
        finally
        {
            cdbHandle.Free();
            senseHandle.Free();
            dataHandle.Free();
        }
    }

    /// <summary>Reads exactly <paramref name="data"/>.Length bytes. A sense report becomes the matching <see cref="CdDriveException"/>.</summary>
    public void ReadAll(ReadOnlySpan<byte> command, Span<byte> data)
    {
        if (Read(command, data, out var transferred) is { } sense) throw SenseError(sense);
        if (transferred != data.Length) throw new CdDriveException(CdDriveError.IoFailure, "The drive returned a partial read.");
    }

    public static CdDriveException SenseError((byte Key, byte Asc, byte Ascq) sense) => new(sense switch
    {
        (2, 0x3A, _) => CdDriveError.NoMedia,
        (2, _, _) or (6, _, _) => CdDriveError.NotReady,
        (5, _, _) => CdDriveError.Unsupported,
        _ => CdDriveError.IoFailure
    }, $"The drive reported sense {sense.Key:X}/{sense.Asc:X2}/{sense.Ascq:X2}.", sense.Key << 16 | sense.Asc << 8 | sense.Ascq);

    public void Eject()
    {
        _ = ioctl(descriptor, CdromLockDoor, 0);
        if (ioctl(descriptor, CdromEject, 0) < 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            throw new CdDriveException(Classify(errno), "The drive did not eject.", errno);
        }
    }

    internal static CdDriveError Classify(int errno) => errno switch
    {
        2 or 6 or 19 => CdDriveError.DriveNotFound, // ENOENT, ENXIO, ENODEV
        1 or 13 => CdDriveError.AccessDenied, // EPERM, EACCES
        123 => CdDriveError.NoMedia, // ENOMEDIUM
        16 => CdDriveError.Busy, // EBUSY
        110 => CdDriveError.Timeout, // ETIMEDOUT
        22 or 25 or 95 => CdDriveError.Unsupported, // EINVAL, ENOTTY, EOPNOTSUPP
        _ => CdDriveError.IoFailure
    };

    public void Dispose()
    {
        var fd = Interlocked.Exchange(ref descriptor, -1);
        if (fd >= 0) _ = close(fd);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SgIoHeader
    {
        public int InterfaceId, DxferDirection;
        public byte CmdLen, MxSbLen;
        public ushort IovecCount;
        public uint DxferLen;
        public IntPtr Dxferp, Cmdp, Sbp;
        public uint Timeout, Flags;
        public int PackId;
        public IntPtr UsrPtr;
        public byte Status, MaskedStatus, MsgStatus, SbLenWr;
        public ushort HostStatus, DriverStatus;
        public int Resid;
        public uint Duration, Info;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);
    [DllImport("libc", SetLastError = true)]
    private static extern int ioctl(int fd, nuint request, ref SgIoHeader header);
    [DllImport("libc", SetLastError = true)]
    private static extern int ioctl(int fd, nuint request, nint argument);
}
