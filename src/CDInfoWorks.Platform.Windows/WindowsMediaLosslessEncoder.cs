using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CDInfoWorks.Platform.Windows;

[SupportedOSPlatform("windows")]
public static class WindowsMediaLosslessEncoder
{
    private const int SampleRate = 44100;
    private const int Channels = 2;
    private const int SampleBits = 16;
    private const int FrameBytes = Channels * SampleBits / 8;
    private static readonly Guid Audio = new("73647561-0000-0010-8000-00AA00389B71");
    private static readonly Guid Pcm = new("00000001-0000-0010-8000-00AA00389B71");
    private static readonly Guid WaveFormatId = new("05589F81-C356-11CE-BF01-00AA0055595A");
    private static readonly Guid Lossless = new("00000163-0000-0010-8000-00AA00389B71");

    public static Task EncodeAsync(string path, Action<Stream> writePcm, CancellationToken token) =>
        Task.Run(() => Encode(path, writePcm, token), token);

    private static void Encode(string path, Action<Stream> writePcm, CancellationToken token)
    {
        Marshal.ThrowExceptionForHR(WMCreateProfileManager(out var manager));
        try
        {
            using var config = FindFormat((ICodecInfo)manager, token);
            // WMT_VER_9_0 profiles support the lossless codec and quality-based VBR.
            manager.CreateEmptyProfile(0x90000, out var profile);
            try
            {
                config.Value.SetStreamNumber(1);
                config.Value.SetStreamName("Audio");
                config.Value.SetConnectionName("Audio");
                profile.AddStream(config.Value);
                Marshal.ThrowExceptionForHR(WMCreateWriter(0, out var writer));
                try
                {
                    writer.SetProfile(profile);
                    writer.GetInputProps(0, out var input);
                    try
                    {
                        SetCdPcm(input);
                        writer.SetInputProps(0, input);
                    }
                    finally { Marshal.ReleaseComObject(input); }
                    token.ThrowIfCancellationRequested();
                    writer.SetOutputFilename(path);
                    writer.BeginWriting();
                    using var stream = new PcmWriter(writer, token);
                    writePcm(stream);
                    token.ThrowIfCancellationRequested();
                    if (stream.Length == 0) throw new InvalidDataException("The source contains no PCM samples.");
                    writer.EndWriting();
                }
                finally { Marshal.ReleaseComObject(writer); }
            }
            finally { Marshal.ReleaseComObject(profile); }
        }
        finally { Marshal.ReleaseComObject(manager); }
    }

    private static StreamConfig FindFormat(ICodecInfo codec, CancellationToken token)
    {
        const int dword = 0;
        const int boolean = 3;
        codec.GetCodecInfoCount(in Audio, out var codecs);
        for (uint index = 0; index < codecs; index++)
        {
            token.ThrowIfCancellationRequested();
            var enabled = 1;
            var passes = 1;
            if (codec.SetCodecEnumerationSetting(in Audio, index, "_VBRENABLED", boolean, in enabled, sizeof(int)) < 0 ||
                codec.SetCodecEnumerationSetting(in Audio, index, "_PASSESUSED", dword, in passes, sizeof(int)) < 0 ||
                codec.GetCodecFormatCount(in Audio, index, out var formats) < 0)
                continue;
            for (uint format = 0; format < formats; format++)
            {
                token.ThrowIfCancellationRequested();
                codec.GetCodecFormat(in Audio, index, format, out var stream);
                var retain = false;
                try
                {
                    retain = IsCdLossless((IMediaProps)stream);
                    if (retain) return new(stream);
                }
                finally { if (!retain) Marshal.ReleaseComObject(stream); }
            }
        }
        throw new NotSupportedException("Windows Media Audio Lossless is unavailable for CD audio.");
    }

    private static bool IsCdLossless(IMediaProps props)
    {
        uint size = 0;
        props.GetMediaType(0, ref size);
        if (size < Marshal.SizeOf<MediaType>() || size > 65536) return false;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            Marshal.ThrowExceptionForHR(props.GetMediaType(buffer, ref size));
            var media = Marshal.PtrToStructure<MediaType>(buffer);
            if (media.Subtype != Lossless || media.FormatLength < Marshal.SizeOf<WaveFormat>() || media.Format == 0) return false;
            var wave = Marshal.PtrToStructure<WaveFormat>(media.Format);
            return wave.Tag == 0x163 && wave.SamplesPerSecond == SampleRate && wave.Channels == Channels && wave.BitsPerSample == SampleBits;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static void SetCdPcm(IInputMediaProps input)
    {
        var wave = new WaveFormat
        {
            Tag = 1, Channels = Channels, SamplesPerSecond = SampleRate, BitsPerSample = SampleBits,
            BytesPerSecond = SampleRate * FrameBytes, BlockAlign = FrameBytes
        };
        var size = Marshal.SizeOf<WaveFormat>();
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(wave, buffer, false);
            var media = new MediaType
            {
                Major = Audio, Subtype = Pcm, FixedSizeSamples = 1, SampleSize = FrameBytes,
                FormatType = WaveFormatId, FormatLength = (uint)size, Format = buffer
            };
            input.SetMediaType(in media);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private sealed class StreamConfig(IStreamConfig value) : IDisposable
    {
        public IStreamConfig Value { get; } = value;
        public void Dispose() => Marshal.ReleaseComObject(Value);
    }

    private sealed class PcmWriter(IWriter writer, CancellationToken token) : Stream
    {
        private byte[] scratch = [];
        private long frames;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => frames * FrameBytes;
        public override long Position { get => Length; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            token.ThrowIfCancellationRequested();
            if (buffer.Length == 0) return;
            if (buffer.Length % FrameBytes != 0) throw new InvalidDataException("Incomplete CD PCM frame.");
            if (scratch.Length < buffer.Length) Array.Resize(ref scratch, buffer.Length);
            buffer.CopyTo(scratch);
            writer.AllocateSample((uint)buffer.Length, out var sample);
            try
            {
                sample.GetBuffer(out var target);
                Marshal.Copy(scratch, 0, target, buffer.Length);
                sample.SetLength((uint)buffer.Length);
                writer.WriteSample(0, (ulong)(frames * 10_000_000 / SampleRate), 0, sample);
                frames += buffer.Length / FrameBytes;
            }
            finally { Marshal.ReleaseComObject(sample); }
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort Tag, Channels;
        public uint SamplesPerSecond, BytesPerSecond;
        public ushort BlockAlign, BitsPerSample, ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MediaType
    {
        public Guid Major, Subtype;
        public int FixedSizeSamples, TemporalCompression;
        public uint SampleSize;
        public Guid FormatType;
        public nint Unknown;
        public uint FormatLength;
        public nint Format;
    }

    [DllImport("wmvcore.dll", ExactSpelling = true)]
    private static extern int WMCreateProfileManager(out IProfileManager manager);

    [DllImport("wmvcore.dll", ExactSpelling = true)]
    private static extern int WMCreateWriter(nint certificate, out IWriter writer);

    // The signatures and vtable order are from wmsdkidl.h and wmsbuffer.h.
    [ComImport, Guid("d16679f2-6ca0-472d-8d31-2f5d55aee155"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IProfileManager
    {
        void CreateEmptyProfile(int version, out IProfile profile);
    }

    [ComImport, Guid("7e51f487-4d93-4f98-8ab4-27d0565adc51"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICodecInfo
    {
        void GetCodecInfoCount(in Guid type, out uint count);
        [PreserveSig] int GetCodecFormatCount(in Guid type, uint codec, out uint count);
        void GetCodecFormat(in Guid type, uint codec, uint format, out IStreamConfig config);
        void GetCodecName(in Guid type, uint codec, nint name, ref uint length);
        void GetCodecFormatDesc(in Guid type, uint codec, uint format, out IStreamConfig config, nint name, ref uint length);
        void GetCodecFormatProp(in Guid type, uint codec, uint format, nint name, out int propertyType, nint value, ref uint size);
        void GetCodecProp(in Guid type, uint codec, nint name, out int propertyType, nint value, ref uint size);
        [PreserveSig] int SetCodecEnumerationSetting(in Guid type, uint codec, [MarshalAs(UnmanagedType.LPWStr)] string name,
            int propertyType, in int value, uint size);
    }

    [ComImport, Guid("96406BDB-2B2B-11d3-B36B-00C04F6108FF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IProfile
    {
        void GetVersion(out int version);
        void GetName(nint name, ref uint length);
        void SetName(nint name);
        void GetDescription(nint text, ref uint length);
        void SetDescription(nint text);
        void GetStreamCount(out uint count);
        void GetStream(uint index, out IStreamConfig stream);
        void GetStreamByNumber(ushort number, out IStreamConfig stream);
        void RemoveStream(IStreamConfig stream);
        void RemoveStreamByNumber(ushort number);
        void AddStream(IStreamConfig stream);
    }

    [ComImport, Guid("96406BDC-2B2B-11d3-B36B-00C04F6108FF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IStreamConfig
    {
        void GetStreamType(out Guid type);
        void GetStreamNumber(out ushort number);
        void SetStreamNumber(ushort number);
        void GetStreamName(nint name, ref ushort length);
        void SetStreamName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetConnectionName(nint name, ref ushort length);
        void SetConnectionName([MarshalAs(UnmanagedType.LPWStr)] string name);
    }

    [ComImport, Guid("96406BCE-2B2B-11d3-B36B-00C04F6108FF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMediaProps
    {
        void GetType(out Guid type);
        [PreserveSig] int GetMediaType(nint type, ref uint size);
    }

    [ComImport, Guid("96406BD5-2B2B-11d3-B36B-00C04F6108FF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInputMediaProps
    {
        void GetType(out Guid type);
        void GetMediaType(nint type, ref uint size);
        void SetMediaType(in MediaType type);
    }

    [ComImport, Guid("96406BD4-2B2B-11d3-B36B-00C04F6108FF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWriter
    {
        void SetProfileById(in Guid profile);
        void SetProfile(IProfile profile);
        void SetOutputFilename([MarshalAs(UnmanagedType.LPWStr)] string filename);
        void GetInputCount(out uint count);
        void GetInputProps(uint input, out IInputMediaProps props);
        void SetInputProps(uint input, IInputMediaProps props);
        void GetInputFormatCount(uint input, out uint count);
        void GetInputFormat(uint input, uint format, out IInputMediaProps props);
        void BeginWriting();
        void EndWriting();
        void AllocateSample(uint size, out ISample sample);
        void WriteSample(uint input, ulong timestamp, uint flags, ISample sample);
    }

    [ComImport, Guid("E1CD3524-03D7-11d2-9EED-006097D2D7CF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISample
    {
        void GetLength(out uint length);
        void SetLength(uint length);
        void GetMaxLength(out uint length);
        void GetBuffer(out nint buffer);
    }
}
