using System.Text.Json;
using System.Text.Json.Serialization;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Platform.Windows.Discs;

// Human-operated read-only diagnostic utility. No access on startup/help/invalid arguments.
var list = args is ["list-drives", "--confirm-device-access"];
var read = args is ["read-toc", _, "--confirm-device-access"];
if (!list && !read)
{
    Console.WriteLine("CDInfoWorks DriveProbe (read-only; no ripping or tagging)");
    Console.WriteLine("list-drives --confirm-device-access");
    Console.WriteLine("read-toc D: --confirm-device-access");
    return args.Length == 0 || args is ["--help"] ? 0 : 2;
}
if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("Device access requires Windows.");
    return 2;
}

var json = new JsonSerializerOptions { WriteIndented = true };
json.Converters.Add(new JsonStringEnumConverter());
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
try
{
    var service = new WindowsCdDriveService();
    if (list)
    {
        Console.WriteLine(JsonSerializer.Serialize(await service.DetectAsync(cts.Token), json));
        return 0;
    }
    var toc = await service.ReadTocAsync(new DriveId(args[1]), cts.Token);
    string? mb = null, freedb = null, submission = null, idNotice = null;
    try
    {
        mb = DiscIdentifiers.MusicBrainz(toc);
        submission = DiscIdentifiers.MusicBrainzSubmissionUri(toc).OriginalString;
        freedb = DiscIdentifiers.Freedb(toc);
    }
    catch (NotSupportedException ex) { idNotice = ex.Message; }
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        Drive = WindowsCdDriveService.NormalizeDrive(args[1]),
        ReadAt = DateTimeOffset.UtcNow,
        Source = "Windows READ_TOC_EX / MSF",
        toc.Tracks, toc.LeadOutLba,
        MusicBrainzId = mb, FreedbId = freedb, SubmissionUri = submission, IdNotice = idNotice
    }, json));
    return 0;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Cancelled. A synchronous device call may take time to return.");
    return 3;
}
catch (CdDriveException ex)
{
    Console.Error.WriteLine(JsonSerializer.Serialize(new { ex.Error, ex.NativeErrorCode, ex.Message }, json));
    return 1;
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}
