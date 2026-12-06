using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

// Compiled for x86 and x64 against the Windows .NET Framework to match the selected DLL.
internal static class LameDllHost
{
    private static int Main(string[] args)
    {
        if (args.Length < 2 || !Path.IsPathRooted(args[0])) return 2;
        const uint searchDllDirectory = 0x100;
        const uint searchSystem32 = 0x800;
        var library = LoadLibraryExW(args[0], IntPtr.Zero, searchDllDirectory | searchSystem32);
        if (library == IntPtr.Zero) return 2;
        try
        {
            if (args.Length == 2 && args[1] == "version")
            {
                var buffer = new byte[265];
                Resolve<GetVersion>(library, "beVersion")(buffer);
                Console.WriteLine("LAME DLL version {0}.{1}", buffer[2], buffer[3]);
                return 0;
            }
            int bitrate;
            int quality;
            if (args.Length != 5 || args[1] != "encode" ||
                !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out bitrate) ||
                !int.TryParse(args[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out quality) ||
                bitrate < 64 || bitrate > 320 || quality < -1 || quality > 9) return 2;
            using (var input = Console.OpenStandardInput())
            using (var output = new FileStream(args[4], FileMode.CreateNew, FileAccess.Write, FileShare.None))
                Encode(library, input, output, bitrate, quality);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.GetType().Name);
            return 1;
        }
        finally { FreeLibrary(library); }
    }

    private static void Encode(IntPtr library, Stream input, Stream output, int bitrate, int quality)
    {
        var init = Resolve<Initialize>(library, "beInitStream");
        var encode = Resolve<EncodeChunk>(library, "beEncodeChunk");
        var flush = Resolve<Flush>(library, "beDeinitStream");
        var close = Resolve<Close>(library, "beCloseStream");
        var vbr = quality >= 0;
        var configuration = new Configuration
        {
            Kind = 256, ApiVersion = 1, Size = Marshal.SizeOf(typeof(Configuration)),
            SampleRate = 44100, ResampleRate = 44100, StereoMode = 1, MpegVersion = 1, Preset = -1,
            Bitrate = vbr ? 0 : bitrate, EnableVbr = vbr ? 1 : 0, VbrQuality = vbr ? quality : 0, VbrMethod = vbr ? 0 : -1
        };
        uint samples, bytes;
        IntPtr stream;
        Check(init(ref configuration, out samples, out bytes, out stream));
        try
        {
            if (stream == IntPtr.Zero || samples == 0 || samples > 65536 || samples % 2 != 0 || bytes == 0 || bytes > 1048576)
                throw new InvalidDataException("Unsupported LAME buffer size.");
            var pcm = new byte[samples * sizeof(short)];
            var encoded = new byte[bytes];
            uint written;
            while (true)
            {
                var count = 0;
                while (count < pcm.Length)
                {
                    var read = input.Read(pcm, count, pcm.Length - count);
                    if (read == 0) break;
                    count += read;
                }
                if (count == 0) break;
                if (count % 4 != 0) throw new InvalidDataException("Partial CD audio frame.");
                Check(encode(stream, (uint)count / sizeof(short), pcm, encoded, out written));
                WriteResult(output, encoded, written);
            }
            Check(flush(stream, encoded, out written));
            WriteResult(output, encoded, written);
        }
        finally { if (stream != IntPtr.Zero) close(stream); }
    }

    private static void WriteResult(Stream output, byte[] encoded, uint count)
    {
        if (count > encoded.Length) throw new InvalidDataException("Invalid LAME output size.");
        output.Write(encoded, 0, (int)count);
    }

    private static T Resolve<T>(IntPtr library, string name) where T : class
    {
        var address = GetProcAddress(library, name);
        if (address == IntPtr.Zero) throw new EntryPointNotFoundException(name);
        return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
    }

    private static void Check(uint result)
    {
        if (result != 0) throw new InvalidDataException("LAME encoder returned an error.");
    }

    // Packed Windows BE_CONFIG / LHV1. Unset fields remain zero.
    [StructLayout(LayoutKind.Explicit, Size = 331, Pack = 1)]
    private struct Configuration
    {
        [FieldOffset(0)] public int Kind;
        [FieldOffset(4)] public int ApiVersion;
        [FieldOffset(8)] public int Size;
        [FieldOffset(12)] public int SampleRate;
        [FieldOffset(16)] public int ResampleRate;
        [FieldOffset(20)] public int StereoMode;
        [FieldOffset(24)] public int Bitrate;
        [FieldOffset(32)] public int Preset;
        [FieldOffset(36)] public int MpegVersion;
        [FieldOffset(68)] public int EnableVbr;
        [FieldOffset(72)] public int VbrQuality;
        [FieldOffset(80)] public int VbrMethod;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint Initialize(ref Configuration configuration, out uint samples, out uint bytes, out IntPtr stream);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint EncodeChunk(IntPtr stream, uint samples, [In] byte[] pcm, [Out] byte[] output, out uint written);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint Flush(IntPtr stream, [Out] byte[] output, out uint written);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint Close(IntPtr stream);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GetVersion([Out] byte[] version);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
    private static extern IntPtr GetProcAddress(IntPtr library, string name);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool FreeLibrary(IntPtr library);
}
