using System.Buffers.Binary;
using System.Runtime.Versioning;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Platform.Windows.Discs;

namespace CDInfoWorks.Platform.Linux.Discs;

/// <summary>Finds optical drives (/dev/sr*) and reads their TOC with MMC READ TOC.</summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxCdDriveService : ICdDriveService
{
    private readonly string sysBlock;
    private readonly string dev;

    public LinuxCdDriveService() : this("/sys/class/block", "/dev") { }
    internal LinuxCdDriveService(string sysBlock, string dev) => (this.sysBlock, this.dev) = (sysBlock, dev);

    public Task<IReadOnlyList<CdDrive>> DetectAsync(CancellationToken cancellationToken) =>
        Task.Run(() => (IReadOnlyList<CdDrive>)Enumerate(), cancellationToken);

    public Task<DiscToc> ReadTocAsync(DriveId drive, CancellationToken cancellationToken) => Task.Run(() =>
    {
        using var scsi = OpenKnown(drive);
        return ReadAudioToc(scsi, cancellationToken);
    }, cancellationToken);

    public static Task EjectAsync(DriveId drive, DiscToc? expected, CancellationToken token) => Task.Run(() =>
    {
        using var scsi = new LinuxCdDriveService().OpenKnown(drive);
        if (expected is not null)
        {
            var current = ReadAudioToc(scsi, token);
            if (current.LeadOutLba != expected.LeadOutLba || !current.Tracks.SequenceEqual(expected.Tracks))
                throw new InvalidDataException("The disc changed before ejection.");
        }
        token.ThrowIfCancellationRequested();
        scsi.Eject();
    }, token);

    internal CdDrive[] Enumerate()
    {
        if (!Directory.Exists(sysBlock)) return [];
        return Directory.EnumerateDirectories(sysBlock, "sr*")
            .Select(Path.GetFileName).OfType<string>()
            .Where(name => name.Length > 2 && name[2..].All(char.IsAsciiDigit))
            .OrderBy(name => int.Parse(name[2..], System.Globalization.CultureInfo.InvariantCulture))
            .Select(name =>
            {
                var vendor = ReadAttribute(name, "vendor");
                var model = ReadAttribute(name, "model");
                var path = Path.Combine(dev, name).Replace('\\', '/');
                var display = string.Join(' ', new[] { path, vendor, model }.Where(text => !string.IsNullOrWhiteSpace(text)));
                return new CdDrive(new(path), display, vendor, model);
            }).ToArray();
    }

    internal LinuxScsi OpenKnown(DriveId drive)
    {
        ArgumentNullException.ThrowIfNull(drive);
        if (!Enumerate().Any(known => known.Id.Value == drive.Value))
            throw new CdDriveException(CdDriveError.DriveNotFound, "The selected optical drive is not available.");
        return LinuxScsi.Open(drive.Value);
    }

    private string? ReadAttribute(string name, string attribute)
    {
        try
        {
            var text = File.ReadAllText(Path.Combine(sysBlock, name, "device", attribute)).Trim();
            return text.Length == 0 ? null : text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static byte[] ReadTocCommand(byte format, byte session, int allocation)
    {
        var command = new byte[10];
        command[0] = 0x43; // READ TOC/PMA/ATIP
        command[1] = 0x02; // MSF addresses
        command[2] = format;
        command[6] = session;
        BinaryPrimitives.WriteUInt16BigEndian(command.AsSpan(7), (ushort)allocation);
        return command;
    }

    internal static DiscToc ReadAudioToc(LinuxScsi scsi, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var buffer = new byte[WindowsTocParser.MaximumBufferSize];
        if (scsi.Read(ReadTocCommand(0, 0, buffer.Length), buffer, out var returned) is { } sense) throw LinuxScsi.SenseError(sense);
        token.ThrowIfCancellationRequested();
        // The reply starts with its own length; trust that over the transfer count, as Windows does.
        if (returned >= 2) returned = Math.Min(returned, BinaryPrimitives.ReadUInt16BigEndian(buffer) + 2);
        DiscToc toc;
        try { toc = WindowsTocParser.Parse(buffer, returned); }
        catch (InvalidDataException ex) { throw new CdDriveException(CdDriveError.InvalidToc, ex.Message, innerException: ex); }
        if (toc.Tracks[0].Kind != TrackKind.Audio || toc.Tracks[^1].Kind != TrackKind.Data) return toc;
        var full = new byte[8192];
        if (scsi.Read(ReadTocCommand(2, 1, full.Length), full, out var fullLength) is not null || fullLength < 4) return toc;
        fullLength = Math.Min(fullLength, BinaryPrimitives.ReadUInt16BigEndian(full) + 2);
        return WindowsTocParser.ProjectCdExtra(toc, full.AsSpan(0, fullLength)) ?? toc;
    }
}
