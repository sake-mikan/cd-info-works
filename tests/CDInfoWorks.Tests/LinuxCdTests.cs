using CDInfoWorks.Platform.Linux.Discs;

// These tests build commands and read a fake sysfs tree; none opens a device, so they run on any OS.
#pragma warning disable CA1416

namespace CDInfoWorks.Tests;

public sealed class LinuxCdTests
{
    [Fact]
    public void ReadCdAsksForAudioWithTheRequestedExtras()
    {
        var plain = LinuxCdAudioSource.ReadCdCommand(0x012345, 24, c2: false, subchannel: false);
        Assert.Equal(new byte[] { 0xBE, 0x04, 0x00, 0x01, 0x23, 0x45, 0x00, 0x00, 24, 0x10, 0x00, 0x00 }, plain);
        Assert.Equal(0x14, LinuxCdAudioSource.ReadCdCommand(0, 1, c2: true, subchannel: false)[9]);
        Assert.Equal(0x01, LinuxCdAudioSource.ReadCdCommand(0, 1, c2: false, subchannel: true)[10]);
    }

    [Fact]
    public void ReadCdMsfCoversThePregapSide()
    {
        var command = LinuxCdAudioSource.ReadCdMsfCommand(-150, 2);
        Assert.Equal(new byte[] { 0xB9, 0x04, 0, 0, 0, 0, 0, 0, 2, 0x10, 0, 0 }, command);
    }

    [Fact]
    public void ReadTocUsesMsfAddresses()
    {
        Assert.Equal(new byte[] { 0x43, 0x02, 0x00, 0, 0, 0, 0x00, 0x03, 0x24, 0 }, LinuxCdDriveService.ReadTocCommand(0, 0, 804));
        Assert.Equal(new byte[] { 0x43, 0x02, 0x02, 0, 0, 0, 0x01, 0x20, 0x00, 0 }, LinuxCdDriveService.ReadTocCommand(2, 1, 8192));
    }

    [Fact]
    public void C2PointersAloneMarkASector()
    {
        var area = new byte[296];
        area[295] = 0x20;
        Assert.False(LinuxCdAudioSource.HasC2Error(area));
        area[10] = 1;
        Assert.True(LinuxCdAudioSource.HasC2Error(area));
    }

    [Fact]
    public void OpticalDrivesComeFromSysfs()
    {
        var root = Directory.CreateTempSubdirectory("cdinfoworks-sysfs-");
        try
        {
            foreach (var (name, vendor, model) in new[] { ("sr1", "PIONEER ", "BD-RW BDR-XD07\n"), ("sr0", "HL-DT-ST", "DVDRAM GP68N"), ("sda", "ATA", "SSD") })
            {
                var device = Directory.CreateDirectory(Path.Combine(root.FullName, name, "device"));
                File.WriteAllText(Path.Combine(device.FullName, "vendor"), vendor);
                File.WriteAllText(Path.Combine(device.FullName, "model"), model);
            }
            Directory.CreateDirectory(Path.Combine(root.FullName, "srx"));
            var drives = new LinuxCdDriveService(root.FullName, "/dev").Enumerate();
            Assert.Equal(["/dev/sr0", "/dev/sr1"], drives.Select(drive => drive.Id.Value));
            Assert.Equal("/dev/sr1 PIONEER BD-RW BDR-XD07", drives[1].DisplayName);
            Assert.Equal("HL-DT-ST", drives[0].Vendor);
        }
        finally { root.Delete(recursive: true); }
    }
}
