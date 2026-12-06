using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Text;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Ripping;
using CDInfoWorks.Infrastructure.Metadata;

namespace CDInfoWorks.Infrastructure.Ripping;

public static class RipQualityLog
{
    public const string FileName = "CDInfoWorks-rip.txt";
    internal const string LegacyFileName = "DiscStudio-rip.txt";
    private const string Header = "CD Info Works rip quality log (v1)";
    private const string LegacyHeader = "DiscStudio rip quality log (v1)";
    private const string FailurePathKey = "CDInfoWorks.QualityLogPath";

    public static string? FailurePath(Exception error) => error.Data[FailurePathKey] as string;

    // Keep each verification attempt, including an automatic attempt cancelled after the audio was published.
    public static string WriteVerification(string baseLogPath, AccurateRipResult? result, string? reason,
        int? verificationOffset, IReadOnlyList<AccurateRipTrackResult>? localChecksums)
    {
        using var reader = new StreamReader(baseLogPath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        if (reader.BaseStream.Length > 1024 * 1024 || reader.ReadLine() is not (Header or LegacyHeader))
            throw new InvalidDataException("Unrecognized rip quality log.");
        var text = new StringBuilder().AppendLine(Header).Append(reader.ReadToEnd());
        text.AppendLine().AppendLine("AccurateRip verification attempt");
        Line(text, "Verification UTC", (result?.CheckedAt ?? DateTimeOffset.UtcNow).ToString("O"));
        Line(text, "AccurateRip", (result?.Status ?? VerificationStatus.NotVerified).ToString());
        if ((reason ?? result?.Reason) is { } detail) Line(text, "Reason", detail);
        if (verificationOffset is int offset) Line(text, "Offset applied during verification (samples)", Number(offset));
        WriteCrcs(text, result is null ? localChecksums : result.Tracks);
        var output = Path.Combine(Path.GetDirectoryName(baseLogPath)!, $"CDInfoWorks-verification-{UniqueSuffix()}.txt");
        WriteNew(output, text.ToString());
        return output;
    }

    internal static string NewFailurePath(string root, RipStatus status) =>
        Path.Combine(root, $"CDInfoWorks-{status.ToString().ToLowerInvariant()}-{UniqueSuffix()}.txt");

    internal static void AddFailurePath(Exception error, string path) => error.Data[FailurePathKey] = path;
    internal static string Number(long number) => number.ToString(CultureInfo.InvariantCulture);

    internal static void Line(StringBuilder text, string name, string value)
    {
        text.Append(name).Append(": ");
        foreach (var ch in value) text.Append(char.IsControl(ch) ? ' ' : ch);
        text.AppendLine();
    }

    internal static StringBuilder Start() => new StringBuilder().AppendLine(Header);

    internal static void WriteNew(string path, string content)
    {
        var working = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(working, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false))) writer.Write(content);
            File.Move(working, path);
        }
        finally
        {
            try { File.Delete(working); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static void WriteCrcs(StringBuilder text, IReadOnlyList<AccurateRipTrackResult>? tracks)
    {
        if (tracks is null) return;
        foreach (var track in tracks)
            text.AppendLine(FormattableString.Invariant($"  Track {track.TrackNumber:00}: {track.Status}, v1 CRC={Hex(track.CrcV1)}, v2 CRC={Hex(track.CrcV2)}, confidence={Count(track.Confidence)}, local v1/v2 confidence={Count(track.V1Confidence)}/{Count(track.V2Confidence)}"));
    }

    /// <summary>Describes a rejected tag value so that invisible or unusual characters stay visible in the log.</summary>
    internal static string TagValueDetail(AudioTagValueException error) =>
        $"field={error.Field}, expected={TagValues(error.Expected)}, stored={TagValues(error.Stored)}";

    private static string TagValues(IReadOnlyList<string>? values) =>
        values is null ? "unknown" : "[" + string.Join(", ", values.Select(QuoteTagValue)) + "]";

    private static string QuoteTagValue(string value)
    {
        const int limit = 512;
        var text = new StringBuilder("\"");
        for (var i = 0; i < value.Length && i < limit; i++)
        {
            var ch = value[i];
            if (char.IsHighSurrogate(ch) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                text.Append(ch).Append(value[++i]);
                continue;
            }
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            var unusual = char.IsControl(ch) || ch > '~' && category is UnicodeCategory.Format or UnicodeCategory.Surrogate or
                UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.SpaceSeparator or
                UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
            if (ch is '"' or '\\') text.Append('\\').Append(ch);
            else if (unusual) text.Append(FormattableString.Invariant($"\\u{(int)ch:X4}"));
            else text.Append(ch);
        }
        text.Append('"');
        if (value.Length > limit) text.Append(FormattableString.Invariant($"...({value.Length} chars)"));
        return text.ToString();
    }

    private static string UniqueSuffix() => FormattableString.Invariant($"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
    private static string Hex(uint? crc) => crc?.ToString("X8", CultureInfo.InvariantCulture) ?? "unknown";
    private static string Count(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "unknown";
}

internal sealed class RipQualityReport(
    string format, DiscToc? toc, string? driveName, DriveReadSettings? settings, bool independentTest, bool autoVerify, bool fromSavedWav = false)
{
    private readonly DateTimeOffset startedAt = DateTimeOffset.UtcNow;
    private readonly List<(bool Test, TrackReadResult Result, bool Complete)> tracks = [];
    private readonly Dictionary<int, long> outputBytes = [];
    private readonly List<(int Track, AudioTagValueException Error)> tagWarnings = [];

    public string Stage { get; set; } = "prepare";
    public bool CopyReadCompleted { get; set; }
    public string? EncoderVersion { get; set; }
    public string? EncoderSettings { get; set; }
    public long? ImageOutputBytes { get; set; }
    public int? CueIndexZeroCount { get; set; }
    public IReadOnlyList<AccurateRipTrackResult>? LocalChecksums { get; set; }
    public ImmutableArray<IndependentTrackResult> PreviousIndependentResults { get; init; } = [];

    public RipQualityReport(string format, RipRequest request) :
        this(format, request.Toc, request.DriveName, request.Settings, request.IndependentTest, request.AutoVerify) { }

    public ImmutableArray<IndependentTrackResult> IndependentResults => !independentTest ? PreviousIndependentResults :
        [.. tracks.Where(entry => !entry.Test && entry.Complete).Select(entry => entry.Result).Select(copy =>
        {
            var test = tracks.FirstOrDefault(entry => entry.Test && entry.Complete && entry.Result.TrackNumber == copy.TrackNumber).Result;
            return new IndependentTrackResult(copy.TrackNumber, test?.Sha256 ?? "", copy.Sha256,
                test is not null && test.Samples == copy.Samples && string.Equals(test.Sha256, copy.Sha256, StringComparison.OrdinalIgnoreCase));
        }).Where(result => result.TestSha256.Length > 0)];

    public void AddTrack(bool test, TrackReadResult result, bool complete = true) => tracks.Add((test, result, complete));
    public void AddOutput(int track, string path) => outputBytes.Add(track, new FileInfo(path).Length);
    public void AddTagWarning(int track, AudioTagValueException error) => tagWarnings.Add((track, error));

    public void WriteCompleted(string staging) =>
        RipQualityLog.WriteNew(Path.Combine(staging, RipQualityLog.FileName), Render(RipStatus.Completed, null));

    public void WriteFailure(string folder, Exception error, CancellationToken token, string? detail = null)
    {
        try
        {
            var status = error is OperationCanceledException && token.IsCancellationRequested ? RipStatus.Cancelled : RipStatus.Failed;
            var path = RipQualityLog.NewFailurePath(folder, status);
            RipQualityLog.WriteNew(path, Render(status, detail ?? error switch
            {
                CdDriveException drive => $"drive-{drive.Error} (native code {drive.NativeErrorCode})",
                AudioTagValueException tag => $"{nameof(AudioTagValueException)}: {RipQualityLog.TagValueDetail(tag)}",
                _ => error.GetType().Name
            }));
            RipQualityLog.AddFailurePath(error, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Report generation must not mask the operation's original failure.
        }
    }

    private string Render(RipStatus status, string? detail)
    {
        var text = RipQualityLog.Start();
        void Add(string name, string value) => RipQualityLog.Line(text, name, value);
        static string Number(long number) => RipQualityLog.Number(number);
        var assembly = Assembly.GetEntryAssembly();
        var version = assembly?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        Add("Application version", version ?? "unknown");
        Add("Started UTC", startedAt.ToString("O"));
        Add("Finished UTC", DateTimeOffset.UtcNow.ToString("O"));
        Add("Drive", driveName ?? "unknown");
        Add("Source", fromSavedWav ? "validated saved WAV PCM" : "audio CD");
        Add("Read settings", settings is null ? "unknown" :
            $"byte-swap={settings.SwapSampleBytes}, requested C2={settings.UseC2Pointers}, cache eviction={settings.EvictDriveCache}, overlap alignment={settings.AlignReadOverlaps}, edge overread={settings.OverreadDiscEdges}");
        if (!fromSavedWav && settings?.UseC2Pointers == true) Add("C2 error pointers", C2Status());
        Add("Read offset (samples)", settings?.ReadOffsetSamples is int offset ? Number(offset) : "unknown/not configured");
        Add("Format", format);
        if (EncoderSettings is not null) Add("Encoder settings", EncoderSettings);
        if (EncoderVersion is not null) Add("Encoder version", EncoderVersion);
        if (toc is not null && RepeatedReadRipper.Supports(toc))
        {
            Add("MusicBrainz Disc ID", DiscIdentifiers.MusicBrainz(toc));
            Add("freedb Disc ID", DiscIdentifiers.Freedb(toc));
            Add("Lead-out LBA", Number(toc.LeadOutLba));
            foreach (var track in toc.Tracks)
                text.AppendLine(FormattableString.Invariant($"  TOC {track.Number:00}: start LBA={track.StartLba}, {track.Kind}, pre-emphasis={track.PreEmphasis}"));
        }
        var readStatus = fromSavedWav ? (CopyReadCompleted ? "Saved PCM validated" : "Saved PCM validation not completed") :
            CopyReadCompleted ? "Completed" : status == RipStatus.Cancelled ? "Cancelled" :
            Stage is "test-read" or "copy-read" ? "Failed" : "Not completed";
        Add("Read", readStatus);
        Add("Output", status.ToString());
        if (ImageOutputBytes is long imageBytes && status == RipStatus.Completed) Add("Disc image output bytes", Number(imageBytes));
        if (CueIndexZeroCount is int gapCount) Add("Detected CUE INDEX 00 entries", Number(gapCount));
        if (detail is not null)
        {
            Add("Stage", Stage);
            Add("Reason", detail);
            Add("Audio published", "no");
        }
        foreach (var (track, error) in tagWarnings)
            Add(FormattableString.Invariant($"Tag not written (track {track:00})"), RipQualityLog.TagValueDetail(error));
        Add("Block method", fromSavedWav ? "Saved WAV SHA-256 validated before FFmpeg" :
            "Two consecutive agreeing successful reads, up to six attempts per block, then retry individual sectors if needed");
        Add("PCM checksum", "SHA-256 over 44.1 kHz, 16-bit little-endian stereo PCM bytes, excluding WAV headers; includes configured offset and edge zero padding");
        Add("Test & Copy", independentTest ? "Enabled, separate full Test and Copy sessions" :
            PreviousIndependentResults.Length > 0 ? "Results from the source WAV rip" : "Not run in this operation");
        if (!fromSavedWav)
            Add("Cache limitation", settings?.EvictDriveCache == true ?
                $"Read sweeps and eviction target {SecureSectorReader.CacheDistanceSectors} distinct sectors. Effectiveness depends on the device." :
                "Drive cache is not bypassed. Matching Test & Copy indicates reproducibility only.");
        foreach (var (test, track, complete) in tracks)
        {
            text.AppendLine(FormattableString.Invariant($"  {(test ? "Test" : "Copy")} {track.TrackNumber:00}: {(complete ? "Completed" : "Incomplete")}, PCM frames={track.Samples}, SHA-256={(complete ? track.Sha256 : "unavailable")}"));
            foreach (var issues in track.Issues.GroupBy(issue => issue.Code))
            {
                var first = issues.First();
                text.AppendLine(FormattableString.Invariant($"    {issues.Key}: {issues.Count()} block(s), first LBA={first.StartLba}, sectors={first.SectorCount}, max attempts={issues.Max(i => i.Attempts)?.ToString(CultureInfo.InvariantCulture) ?? "n/a"}"));
            }
            if (!test && outputBytes.TryGetValue(track.TrackNumber, out var bytes))
                text.AppendLine(FormattableString.Invariant($"    Output bytes={(status == RipStatus.Completed ? Number(bytes) : "unpublished")}"));
        }
        foreach (var result in IndependentResults)
            text.AppendLine(FormattableString.Invariant($"  Test & Copy {result.TrackNumber:00}: {(result.Match ? "Match" : "MISMATCH")}, Test SHA-256={result.TestSha256}, Copy SHA-256={result.CopySha256}"));

        if (RippingFeatures.AccurateRip)
        {
            Add("AccurateRip at output", "NotVerified");
            Add("AccurateRip reason", status != RipStatus.Completed ? "output-not-completed" :
                !autoVerify ? "automatic-verification-disabled" : settings?.ReadOffsetSamples is null && !fromSavedWav ? "offset-not-configured" : "awaiting-verification");
            RipQualityLog.WriteCrcs(text, LocalChecksums);
        }
        return text.ToString();
    }

    // "requested C2" alone does not say whether the drive returned C2 data: each track's reader
    // records read-c2-unavailable once when the drive refuses and it falls back to normal reads.
    private string C2Status()
    {
        var read = tracks.Select(entry => entry.Result).ToArray();
        if (read.Length == 0) return "requested; no sectors were read";
        var refused = read.Where(track => track.Issues.Any(issue => issue.Code == "read-c2-unavailable"))
            .Select(track => track.TrackNumber).Distinct().Order().ToArray();
        var suspect = read.Sum(track => track.Issues.Count(issue => issue.Code == "read-c2-suspect"));
        var flagged = FormattableString.Invariant($"{suspect} block(s) flagged and reread");
        if (refused.Length == 0) return "used for all reads; " + flagged;
        if (refused.Length == read.Select(track => track.TrackNumber).Distinct().Count())
            return "unavailable on this drive; normal reads were used";
        return "used, except tracks " + string.Join(", ", refused.Select(number => number.ToString("00", CultureInfo.InvariantCulture))) +
            " where the drive refused and normal reads were used; " + flagged;
    }
}
