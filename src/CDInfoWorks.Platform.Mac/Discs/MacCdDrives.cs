using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Xml;
using System.Xml.Linq;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Platform.Windows.Discs;

namespace CDInfoWorks.Platform.Mac.Discs;

/// <summary>Finds optical drives and the TOC of their disc in the I/O Registry, which any user may read.</summary>
[SupportedOSPlatform("macos")]
public sealed class MacCdDriveService : ICdDriveService
{
    // The common base class of CD, DVD and Blu-ray drives.
    private const string DriveClass = "IOCDBlockStorageDevice";
    private readonly Func<CancellationToken, string> registry;

    public MacCdDriveService() : this(token => Run("/usr/sbin/ioreg", token, "-a", "-r", "-l", "-c", DriveClass)) { }
    internal MacCdDriveService(Func<CancellationToken, string> registry) => this.registry = registry;

    /// <summary>One drive. The device name and TOC are present only while a CD is in it.</summary>
    internal sealed record Entry(CdDrive Drive, string? BsdName, byte[]? FullToc);

    public Task<IReadOnlyList<CdDrive>> DetectAsync(CancellationToken cancellationToken) =>
        Task.Run(() => (IReadOnlyList<CdDrive>)Entries(cancellationToken).Select(entry => entry.Drive).ToArray(), cancellationToken);

    public Task<DiscToc> ReadTocAsync(DriveId drive, CancellationToken cancellationToken) =>
        Task.Run(() => ReadToc(drive, cancellationToken), cancellationToken);

    public static Task EjectAsync(DriveId drive, DiscToc? expected, CancellationToken token) => Task.Run(() =>
    {
        var service = new MacCdDriveService();
        if (expected is not null)
        {
            var current = service.ReadToc(drive, token);
            if (current.LeadOutLba != expected.LeadOutLba || !current.Tracks.SequenceEqual(expected.Tracks))
                throw new InvalidDataException("The disc changed before ejection.");
        }
        Run("/usr/sbin/diskutil", token, "eject", "/dev/" + service.Disc(drive, token).BsdName);
    }, token);

    internal DiscToc ReadToc(DriveId drive, CancellationToken token)
    {
        var disc = Disc(drive, token);
        if (disc.FullToc is null) throw new CdDriveException(CdDriveError.InvalidToc, "The disc has no CD table of contents.");
        try { return ParseFullToc(disc.FullToc); }
        catch (InvalidDataException ex) { throw new CdDriveException(CdDriveError.InvalidToc, ex.Message, innerException: ex); }
    }

    /// <summary>The drive with a disc in it, looked up again each time because the device name changes with the disc.</summary>
    internal Entry Disc(DriveId drive, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(drive);
        var entry = Entries(token).FirstOrDefault(known => known.Drive.Id == drive) ??
            throw new CdDriveException(CdDriveError.DriveNotFound, "The selected optical drive is not available.");
        return entry.BsdName is null ? throw new CdDriveException(CdDriveError.NoMedia, "There is no disc in the drive.") : entry;
    }

    internal Entry[] Entries(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return ParseRegistry(registry(token));
    }

    internal static Entry[] ParseRegistry(string plist)
    {
        if (string.IsNullOrWhiteSpace(plist)) return []; // ioreg prints nothing when no drive is connected
        XElement? root;
        try
        {
            using var reader = XmlReader.Create(new StringReader(plist), new() { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            root = XDocument.Load(reader).Root?.Element("array");
        }
        catch (XmlException ex) { throw new CdDriveException(CdDriveError.IoFailure, "The drive list could not be read.", innerException: ex); }
        var entries = new List<Entry>();
        foreach (var device in (root?.Elements("dict") ?? []).OrderBy(device => Number(device, "IORegistryEntryID")))
        {
            var details = Value(device, "Device Characteristics");
            var vendor = Text(details, "Vendor Name");
            var model = Text(details, "Product Name");
            var name = string.Join(' ', new[] { vendor, model }.Where(text => text is not null));
            if (name.Length == 0) name = "Optical drive";
            var same = entries.Count(entry => entry.Drive.Vendor == vendor && entry.Drive.Model == model);
            if (same > 0) name += FormattableString.Invariant($" ({same + 1})");
            var disc = Descendants(device).FirstOrDefault(node => Text(node, "BSD Name") is not null && Value(node, "Whole")?.Name != "false");
            var toc = Value(disc, "TOC") is { Name.LocalName: "data" } data ? Convert.FromBase64String(data.Value) : null;
            entries.Add(new(new CdDrive(new(Number(device, "IORegistryEntryID").ToString(CultureInfo.InvariantCulture)), name, vendor, model)
                { IdIsReadable = false }, Text(disc, "BSD Name"), toc));
        }
        return [.. entries];
    }

    private static IEnumerable<XElement> Descendants(XElement node) => Value(node, "IORegistryEntryChildren") is { } children
        ? children.Elements("dict").SelectMany(child => Descendants(child).Prepend(child)) : [];
    private static XElement? Value(XElement? dictionary, string key) =>
        dictionary?.Elements("key").FirstOrDefault(element => element.Value == key)?.ElementsAfterSelf().FirstOrDefault();
    private static string? Text(XElement? dictionary, string key) =>
        Value(dictionary, key) is { Name.LocalName: "string" } text && text.Value.Trim() is { Length: > 0 } value ? value : null;
    private static ulong Number(XElement dictionary, string key) =>
        ulong.TryParse(Value(dictionary, key)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;

    /// <summary>Turns the full TOC that macOS keeps into the short form the shared parser checks.</summary>
    internal static DiscToc ParseFullToc(ReadOnlySpan<byte> full)
    {
        if (full.Length < 4) throw new InvalidDataException("Truncated TOC.");
        var length = Math.Min(full.Length, BinaryPrimitives.ReadUInt16BigEndian(full) + 2);
        full = full[..length];
        var tracks = new SortedDictionary<byte, byte[]>();
        byte[]? leadOut = null;
        var leadOutSession = 0;
        for (var at = 4; at + 11 <= full.Length; at += 11)
        {
            var entry = full.Slice(at, 11); // session, ADR/control, TNO, point, min, sec, frame, zero, pmin, psec, pframe
            if (entry[1] >> 4 != 1) continue;
            byte[] descriptor = [0, entry[1], entry[3], 0, 0, entry[8], entry[9], entry[10]];
            if (entry[3] is >= 1 and <= 99) tracks[entry[3]] = descriptor;
            else if (entry[3] == 0xA2 && entry[0] > leadOutSession)
            {
                descriptor[2] = 0xAA;
                (leadOut, leadOutSession) = (descriptor, entry[0]);
            }
        }
        if (tracks.Count == 0 || leadOut is null) throw new InvalidDataException("The TOC has no tracks or lead-out.");
        var table = new byte[4 + (tracks.Count + 1) * 8];
        BinaryPrimitives.WriteUInt16BigEndian(table, (ushort)(table.Length - 2));
        table[2] = tracks.Keys.First();
        table[3] = tracks.Keys.Last();
        var offset = 4;
        foreach (var descriptor in tracks.Values.Append(leadOut))
        {
            descriptor.CopyTo(table, offset);
            offset += 8;
        }
        var toc = WindowsTocParser.Parse(table, table.Length);
        return toc.Tracks[0].Kind == TrackKind.Audio && toc.Tracks[^1].Kind == TrackKind.Data
            ? WindowsTocParser.ProjectCdExtra(toc, full) ?? toc : toc;
    }

    internal static string Run(string program, CancellationToken token, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments)
            { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }) ??
            throw new CdDriveException(CdDriveError.IoFailure, $"Could not start {program}.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            var output = process.StandardOutput.ReadToEndAsync(limit.Token).GetAwaiter().GetResult();
            var message = errors.GetAwaiter().GetResult().Trim();
            process.WaitForExitAsync(limit.Token).GetAwaiter().GetResult();
            return process.ExitCode == 0 ? output
                : throw new CdDriveException(CdDriveError.IoFailure, $"{program} failed: {message}", process.ExitCode);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(); } catch (InvalidOperationException) { }
            token.ThrowIfCancellationRequested();
            throw new CdDriveException(CdDriveError.Timeout, $"{program} did not finish.");
        }
    }
}
