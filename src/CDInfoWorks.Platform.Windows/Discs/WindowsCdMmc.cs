using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace CDInfoWorks.Platform.Windows.Discs;

[SupportedOSPlatform("windows")]
internal static class WindowsCdMmc
{
    internal static bool ReadEdge(SafeFileHandle handle, int lba, int count, Span<byte> audio, CancellationToken token)
    {
        const uint scsiPassThrough = 0x0004D004;
        const int senseSize = 32;
        var command = new byte[16];
        command[0] = 0xB9; // READ CD MSF
        command[1] = 0x04; // CD-DA
        WriteAddress(command.AsSpan(3, 3), lba);
        WriteAddress(command.AsSpan(6, 3), lba + count);
        command[9] = 0x10; // user data only
        var headerSize = Marshal.SizeOf<PassThrough>();
        var dataOffset = headerSize + senseSize;
        var size = dataOffset + audio.Length;
        var request = new PassThrough
        {
            Length = (ushort)headerSize, CdbLength = 12, SenseLength = senseSize, DataIn = 1,
            TransferLength = (uint)audio.Length, TimeoutSeconds = 8, DataOffset = (nuint)dataOffset,
            SenseOffset = (uint)headerSize, Cdb = command
        };
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.Copy(new byte[size], 0, buffer, size);
            Marshal.StructureToPtr(request, buffer, false);
            token.ThrowIfCancellationRequested();
            var success = DeviceIoControl(handle, scsiPassThrough, buffer, size, buffer, size, out var returned, IntPtr.Zero);
            token.ThrowIfCancellationRequested();
            if (!success || returned < size) return false;
            var result = Marshal.PtrToStructure<PassThrough>(buffer);
            if (result.ScsiStatus != 0 || result.TransferLength != audio.Length) return false;
            var data = new byte[audio.Length];
            Marshal.Copy(buffer + dataOffset, data, 0, data.Length);
            data.CopyTo(audio);
            return true;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static void WriteAddress(Span<byte> target, int lba)
    {
        var frames = lba + 150;
        target[0] = (byte)(frames / 4500);
        target[1] = (byte)(frames / 75 % 60);
        target[2] = (byte)(frames % 75);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PassThrough
    {
        public ushort Length;
        public byte ScsiStatus, PathId, TargetId, Lun, CdbLength, SenseLength, DataIn;
        public uint TransferLength, TimeoutSeconds;
        public nuint DataOffset;
        public uint SenseOffset;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] Cdb;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, IntPtr input, int inputSize,
        IntPtr output, int outputSize, out int returned, IntPtr overlapped);
}
