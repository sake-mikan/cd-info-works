using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Encoding;
using CDInfoWorks.Domain.Ripping;
using CDInfoWorks.Infrastructure.Exporting;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Ripping;
using CDInfoWorks.Platform.Mac.Discs;

// Parsing runs on any OS. Tests that call macOS return at once elsewhere.
#pragma warning disable CA1416

namespace CDInfoWorks.Tests;

public sealed class MacCdTests
{
    // Two audio tracks at 0 and 640, lead-out at 1500: the disc in Fixtures/mac-cd-drive.c.
    private static readonly byte[] Disc = FullToc((1, 0x10, 1, 0), (1, 0x10, 2, 640), (1, 0x10, 0xA2, 1500));

    private static byte[] FullToc(params (byte Session, byte Control, byte Point, int Lba)[] entries)
    {
        var toc = new byte[4 + entries.Length * 11];
        BinaryPrimitives.WriteUInt16BigEndian(toc, (ushort)(toc.Length - 2));
        toc[2] = 1;
        toc[3] = entries.Max(entry => entry.Session);
        for (var i = 0; i < entries.Length; i++)
        {
            var (session, control, point, lba) = entries[i];
            var time = lba + 150;
            byte[] entry = [session, control, 0, point, 0, 0, 0, 0, (byte)(time / 4500), (byte)(time / 75 % 60), (byte)(time % 75)];
            entry.CopyTo(toc, 4 + i * 11);
        }
        return toc;
    }

    private static string Drive(int id, string? disc, string name = "DVDRAM GP68N") => $"""
        <dict><key>IOObjectClass</key><string>IODVDServices</string><key>IORegistryEntryID</key><integer>{id}</integer>
        <key>Device Characteristics</key><dict><key>Product Name</key><string>{name}    </string><key>Vendor Name</key><string>HL-DT-ST</string></dict>
        {(disc is null ? "" : $"<key>IORegistryEntryChildren</key><array><dict><key>IOObjectClass</key><string>IODVDBlockStorageDriver</string><key>IORegistryEntryChildren</key><array>{disc}</array></dict></array>")}</dict>
        """;
    private static string Media(byte[]? toc) => $"""
        <dict><key>BSD Name</key><string>disk77</string><key>Whole</key><true/>{(toc is null ? "" : $"<key>TOC</key><data>\n{Convert.ToBase64String(toc)}\n</data>")}</dict>
        """;
    private static string Registry(params string[] drives) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0"><array>{string.Concat(drives)}</array></plist>
        """;

    [Fact]
    public void DrivesComeFromTheRegistry()
    {
        Assert.Empty(MacCdDriveService.ParseRegistry(""));
        var entries = MacCdDriveService.ParseRegistry(Registry(Drive(20, null), Drive(3, Media(Disc))));
        Assert.Equal(["3", "20"], entries.Select(entry => entry.Drive.Id.Value));
        Assert.Equal(["HL-DT-ST DVDRAM GP68N", "HL-DT-ST DVDRAM GP68N (2)"], entries.Select(entry => entry.Drive.ShortName));
        Assert.Equal(("HL-DT-ST", "DVDRAM GP68N"), (entries[0].Drive.Vendor, entries[0].Drive.Model));
        Assert.Equal(["disk77", null], entries.Select(entry => entry.BsdName));
        Assert.Equal(Disc, entries[0].FullToc);
    }

    [Fact]
    public async Task MissingDrivesDiscsAndTocsAreReported()
    {
        var service = new MacCdDriveService(_ => Registry(Drive(1, null), Drive(2, Media(null)), Drive(3, Media(Disc))));
        foreach (var (id, error) in new[] { ("9", CdDriveError.DriveNotFound), ("1", CdDriveError.NoMedia), ("2", CdDriveError.InvalidToc) })
            Assert.Equal(error, (await Assert.ThrowsAsync<CdDriveException>(() => service.ReadTocAsync(new(id), default))).Error);
        var toc = await service.ReadTocAsync(new("3"), default);
        Assert.Equal([0, 640], toc.Tracks.Select(track => track.StartLba));
        Assert.Equal(1500, toc.LeadOutLba);
    }

    [Fact]
    public void CdExtraEndsAtTheAudioSession()
    {
        var toc = MacCdDriveService.ParseFullToc(FullToc((1, 0x10, 0xA0, 0), (1, 0x10, 0xA2, 1500), (1, 0x10, 1, 0), (1, 0x11, 2, 640),
            (1, 0x50, 0xB0, 0), (2, 0x14, 0xA2, 20000), (2, 0x14, 3, 12900)));
        Assert.Equal([1, 2], toc.Tracks.Select(track => track.Number));
        Assert.Equal(1500, toc.LeadOutLba);
        Assert.True(toc.Tracks[1].PreEmphasis);
        Assert.Throws<InvalidDataException>(() => MacCdDriveService.ParseFullToc([0, 2, 1, 1]));
    }

    [Fact]
    public async Task RealRegistryAndDeviceCallsWork()
    {
        if (!OperatingSystem.IsMacOS()) return;
        Assert.All(await new MacCdDriveService().DetectAsync(default), drive => Assert.NotEmpty(drive.DisplayName));
        // Any whole disk has the same structure as a disc, so this checks the parser against real ioreg output.
        var disks = MacCdDriveService.ParseRegistry(MacCdDriveService.Run("/usr/sbin/ioreg", default, "-a", "-r", "-l", "-c", "IOBlockStorageDevice"));
        Assert.Contains(disks, disk => disk.BsdName?.StartsWith("disk", StringComparison.Ordinal) == true && disk.Drive.Id.Value != "0");
    }

    private static uint Sample(int index) => unchecked((uint)index * 2654435761u);

    [Fact]
    public async Task RipsFromAStandInDrive()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var folder = Directory.CreateTempSubdirectory("cdinfoworks-mac-").FullName;
        try
        {
            var library = Path.Combine(folder, "drive.dylib");
            MacCdDriveService.Run("/usr/bin/cc", default, "-Wall", "-Werror", "-dynamiclib", "-o", library,
                Path.Combine(AppContext.BaseDirectory, "Fixtures", "mac-cd-drive.c"));
            var handle = NativeLibrary.Load(library);
            NativeLibrary.SetDllImportResolver(typeof(MacCdAudioSource).Assembly, (name, _, _) => name == "libc" ? handle : IntPtr.Zero);

            var drives = new MacCdDriveService(_ => Registry(Drive(3, Media(Disc))));
            var source = new MacCdAudioSource(drives);
            var toc = await drives.ReadTocAsync(new("3"), default);
            using (var session = source.Open(new("3"), default))
            {
                var audio = new byte[60 * 2352];
                session.ReadSectors(70, audio, default);
                for (var i = 0; i < audio.Length / 4; i++)
                    Assert.Equal(Sample(70 * 588 + i), BinaryPrimitives.ReadUInt32LittleEndian(audio.AsSpan(i * 4)));
                var checkedAudio = new byte[audio.Length];
                var suspects = new bool[60];
                Assert.True(session.TryReadWithC2(70, checkedAudio, suspects, default));
                Assert.Equal(audio, checkedAudio);
                Assert.Equal([30], suspects.Select((suspect, i) => (suspect, i)).Where(item => item.suspect).Select(item => item.i));
                Assert.Equal((1, 1), session.ReadTrackIndex(599, default));
                Assert.Equal((2, 0), session.ReadTrackIndex(600, default));
                Assert.Equal((2, 1), session.ReadTrackIndex(640, default));
                Assert.Throws<CdDriveException>(() => session.ReadSectors(1499, new byte[2 * 2352], default));
            }

            var rip = await new RepeatedReadRipper(source).RipAsync(new(new("3"), toc, [1, 2], new(6, UseC2Pointers: false), folder)
                { IndependentTest = true }, null, default);
            Assert.Equal(RipStatus.Completed, rip.Status);
            Assert.All(rip.IndependentResults, result => Assert.True(result.Match));
            foreach (var track in rip.Tracks)
            {
                var wave = await File.ReadAllBytesAsync(track.PcmPath);
                var first = toc.Tracks[track.TrackNumber - 1].StartLba * 588 + 6;
                for (var i = 0; i < track.Samples; i++)
                    Assert.Equal(first + i < 1500 * 588 ? Sample(first + i) : 0u, BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(44 + i * 4)));
            }

            if (FfmpegAlbumExporter.FindEncoder(null) is not { } ffmpeg) return;
            using var http = new HttpClient();
            var export = await new FfmpegAlbumExporter(new CoverArtArchive(http)).ExportAsync(new(rip, null, AudioFormat.Flac, folder,
                new Dictionary<int, string> { [1] = "01", [2] = "02" }, ffmpeg, false), default);
            foreach (var track in rip.Tracks)
            {
                using var decoder = Process.Start(new ProcessStartInfo(ffmpeg, ["-v", "error", "-i",
                    Path.Combine(export.Folder, $"0{track.TrackNumber}.flac"), "-f", "s16le", "-"]) { RedirectStandardOutput = true })!;
                using var decoded = new MemoryStream();
                await decoder.StandardOutput.BaseStream.CopyToAsync(decoded);
                Assert.Equal((await File.ReadAllBytesAsync(track.PcmPath))[44..], decoded.ToArray());
            }
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
