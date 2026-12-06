using System.Text.Json;
using System.Collections.Immutable;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Ripping;
using CDInfoWorks.Infrastructure.Metadata;

namespace CDInfoWorks.Infrastructure.Ripping;

public static class RipLogReader
{
    public static async Task<RipResult> ReadAsync(string path, DiscToc toc, CancellationToken token)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 4 * 1024 * 1024) throw new InvalidDataException("Rip log is too large.");
        var log = await JsonSerializer.DeserializeAsync<Log>(stream, cancellationToken: token).ConfigureAwait(false);
        if (log is not { Method: "two agreeing reads per block", Tracks: { } entries } ||
            log.LeadOutLba != toc.LeadOutLba || entries.Length != toc.Tracks.Length ||
            (log.MusicBrainzDiscId is { } id && id != DiscIdentifiers.MusicBrainz(toc)) ||
            log.ReadOffsetSamples is < -DriveReadSettings.MaximumOffsetSamples or > DriveReadSettings.MaximumOffsetSamples)
            throw new InvalidDataException("Rip log does not match the scanned CD.");

        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var tracks = new List<TrackReadResult>();
        for (var i = 0; i < entries.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var number = toc.Tracks[i].Number;
            var end = i + 1 == entries.Length ? toc.LeadOutLba : toc.Tracks[i + 1].StartLba;
            var samples = (long)(end - toc.Tracks[i].StartLba) * CdWave.FramesPerSector;
            var name = FormattableString.Invariant($"Track{number:00}.wav");
            if (entries[i] is not { } entry || entry.TrackNumber != number || entry.Samples != samples ||
                entry.File != name || entry.Sha256 is not { Length: 64 } || !entry.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException("Rip log track information does not match the scanned CD.");
            var wave = Path.Combine(folder, name);
            using (var waveFile = File.OpenRead(wave)) CdWave.FindPcm(waveFile, samples * CdWave.BytesPerFrame);
            var issues = (entry.Issues ?? []).Where(issue => issue is { } &&
                issue.TrackNumber == number && issue.Code is "disc-edge-zero-padding" or "read-retried" or "read-disagreed" or "read-io-error");
            tracks.Add(new(number, wave, entry.Sha256, samples, [.. issues]));
        }
        var qualityLog = Path.Combine(folder, RipQualityLog.FileName);
        if (!File.Exists(qualityLog)) qualityLog = Path.Combine(folder, RipQualityLog.LegacyFileName);
        var independent = (log.IndependentResults ?? []).Where(result => result is not null &&
            result.TestSha256 is { Length: 64 } && result.TestSha256.All(Uri.IsHexDigit) &&
            tracks.Any(track => track.TrackNumber == result.TrackNumber && track.Sha256 == result.CopySha256) &&
            result.Match == string.Equals(result.TestSha256, result.CopySha256, StringComparison.OrdinalIgnoreCase)).ToImmutableArray();
        return new RipResult(RipStatus.Completed, [.. tracks], path)
        {
            AppliedReadOffsetSamples = log.ReadOffsetSamples, DriveName = log.DriveName,
            ReadSettings = log.SwapSampleBytes is bool swap ? new(log.ReadOffsetSamples, log.UseC2Pointers)
            {
                SwapSampleBytes = swap, EvictDriveCache = log.EvictDriveCache, AlignReadOverlaps = log.AlignReadOverlaps,
                OverreadDiscEdges = log.OverreadDiscEdges
            } : null,
            QualityLogPath = File.Exists(qualityLog) ? qualityLog : null,
            IndependentResults = independent
        };
    }

    private sealed record Log(string? Method, int? ReadOffsetSamples, int LeadOutLba, Entry?[]? Tracks,
        bool? SwapSampleBytes, string? MusicBrainzDiscId, string? DriveName, IndependentTrackResult[]? IndependentResults,
        bool UseC2Pointers = false, bool EvictDriveCache = false, bool AlignReadOverlaps = false, bool OverreadDiscEdges = false);
    private sealed record Entry(int TrackNumber, string? File, long Samples, string? Sha256, ReadIssue[]? Issues);
}
