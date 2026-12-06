using System.ComponentModel;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Platform.Windows.Discs;

namespace CDInfoWorks.Tests;

public sealed class WindowsCdDriveServiceTests
{
    private sealed class FakeDevice : IWindowsCdDeviceAccess
    {
        public int Enumerations { get; private set; }
        public int Reads { get; private set; }
        public string? LastDrive { get; private set; }
        public Exception? Failure { get; init; }
        public byte[] Data { get; init; } = WindowsTocParserTests.PublishedToc();
        public Action? OnRead { get; init; }
        public IReadOnlyList<CdDrive> EnumerateDrives()
        {
            Enumerations++;
            return [new(new("D:"), "D:", null, null)];
        }
        public byte[] ReadToc(string drive, CancellationToken cancellationToken)
        {
            Reads++;
            LastDrive = drive;
            OnRead?.Invoke();
            if (Failure is not null) throw Failure;
            return Data;
        }
    }

    [Fact]
    public async Task EnumerationDoesNotProbeMedia()
    {
        var device = new FakeDevice();
        Assert.Single(await new WindowsCdDriveService(device).DetectAsync(CancellationToken.None));
        Assert.Equal(0, device.Reads);
    }

    [Fact]
    public async Task ReadUsesNormalizedOpticalDriveAndParsesToc()
    {
        var device = new FakeDevice();
        var toc = await new WindowsCdDriveService(device).ReadTocAsync(new("d:\\"), CancellationToken.None);
        Assert.Equal("D:", device.LastDrive);
        Assert.Equal(95312, toc.LeadOutLba);
    }

    [Fact]
    public async Task NonOpticalDriveIsNeverOpened()
    {
        var device = new FakeDevice();
        var ex = await Assert.ThrowsAsync<CdDriveException>(() =>
            new WindowsCdDriveService(device).ReadTocAsync(new("C:"), CancellationToken.None));
        Assert.Equal(CdDriveError.DriveNotFound, ex.Error);
        Assert.Equal(0, device.Reads);
    }

    [Theory]
    [InlineData("D:\\folder")]
    [InlineData("\\\\.\\PhysicalDrive0")]
    [InlineData("D:relative")]
    [InlineData("1:")]
    [InlineData("")]
    public void ArbitraryPathsAreRejectedBeforeIo(string input)
    {
        var device = new FakeDevice();
        Assert.Throws<ArgumentException>(() => { _ = new WindowsCdDriveService(device).ReadTocAsync(new(input), CancellationToken.None); });
        Assert.Equal(0, device.Enumerations);
    }

    [Theory]
    [InlineData(5, CdDriveError.AccessDenied)]
    [InlineData(1112, CdDriveError.NoMedia)]
    [InlineData(21, CdDriveError.NotReady)]
    [InlineData(32, CdDriveError.Busy)]
    [InlineData(1460, CdDriveError.Timeout)]
    [InlineData(1167, CdDriveError.DriveNotFound)]
    [InlineData(50, CdDriveError.Unsupported)]
    [InlineData(1117, CdDriveError.IoFailure)]
    public async Task NativeFailuresRemainDistinct(int code, CdDriveError expected)
    {
        var device = new FakeDevice { Failure = new Win32Exception(code) };
        var ex = await Assert.ThrowsAsync<CdDriveException>(() =>
            new WindowsCdDriveService(device).ReadTocAsync(new("D:"), CancellationToken.None));
        Assert.Equal(expected, ex.Error);
        Assert.Equal(code, ex.NativeErrorCode);
    }

    [Fact]
    public async Task InvalidTocIsNotReportedAsNoMedia()
    {
        var device = new FakeDevice { Data = [] };
        var ex = await Assert.ThrowsAsync<CdDriveException>(() =>
            new WindowsCdDriveService(device).ReadTocAsync(new("D:"), CancellationToken.None));
        Assert.Equal(CdDriveError.InvalidToc, ex.Error);
    }

    [Fact]
    public async Task PreCancelledRequestsNeverAccessDevice()
    {
        var device = new FakeDevice();
        var service = new WindowsCdDriveService(device);
        var token = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.DetectAsync(token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ReadTocAsync(new("D:"), token));
        Assert.Equal(0, device.Enumerations);
        Assert.Equal(0, device.Reads);
    }

    [Fact]
    public async Task CancellationAfterSynchronousIoDiscardsResult()
    {
        using var cts = new CancellationTokenSource();
        var device = new FakeDevice { OnRead = cts.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new WindowsCdDriveService(device).ReadTocAsync(new("D:"), cts.Token));
    }
}
