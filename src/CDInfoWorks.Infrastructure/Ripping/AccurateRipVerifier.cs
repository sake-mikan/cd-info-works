using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Ripping;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Networking;

namespace CDInfoWorks.Infrastructure.Ripping;

public readonly record struct AccurateRipDiscId(int Count, uint OffsetSum, uint WeightedSum, uint CddbId)
{
    public static AccurateRipDiscId FromToc(DiscToc toc)
    {
        if (!RepeatedReadRipper.Supports(toc)) throw new NotSupportedException("Only standard audio CDs are supported.");
        var offsets = toc.Tracks.Select(t => t.StartLba).Append(toc.LeadOutLba);
        uint sum = 0, weighted = 0, index = 0;
        foreach (var offset in offsets)
        {
            sum += (uint)offset;
            weighted += (uint)Math.Max(1, offset) * ++index;
        }
        return new(toc.Tracks.Length, sum, weighted, uint.Parse(DiscIdentifiers.Freedb(toc), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }

    public Uri LookupUri => new(FormattableString.Invariant(
        $"https://www.accuraterip.com/accuraterip/{OffsetSum & 15:x}/{(OffsetSum >> 4) & 15:x}/{(OffsetSum >> 8) & 15:x}/dBAR-{Count:000}-{OffsetSum:x8}-{WeightedSum:x8}-{CddbId:x8}.bin"));
}

public readonly record struct AccurateRipChecksums(uint V1, uint V2);

public sealed class AccurateRipVerifier(HttpClient http, string userAgent) : IAccurateRipVerifier
{
    internal const int FirstTrackSkip = 2939;
    internal const int LastTrackSkip = 2940;

    public async Task<AccurateRipResult> VerifyAsync(DiscToc toc, RipResult rip, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var offset = rip.AppliedReadOffsetSamples is not null ? 0 : rip.VerificationReadOffsetSamples;
        if (rip.Status != RipStatus.Completed || rip.Tracks.IsDefaultOrEmpty || offset is null)
            return Result(VerificationStatus.NotVerified, rip) with { Reason = offset is null ? "offset-not-configured" : "no-completed-tracks" };
        if (offset is < -DriveReadSettings.MaximumOffsetSamples or > DriveReadSettings.MaximumOffsetSamples)
            throw new ArgumentOutOfRangeException(nameof(rip));
        var checksums = await Task.Run(() => ComputeRip(toc, rip, offset.Value, cancellationToken), cancellationToken).ConfigureAwait(false);
        return await VerifyChecksumsAsync(toc, checksums, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AccurateRipResult> VerifyChecksumsAsync(DiscToc toc, IReadOnlyList<AccurateRipTrackResult> checksums,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = AccurateRipDiscId.FromToc(toc);
        if (checksums.Count == 0 || checksums.Any(t => t.TrackNumber < 1 || t.TrackNumber > id.Count ||
            t.CrcV1 is null || t.CrcV2 is null) || checksums.Select(t => t.TrackNumber).Distinct().Count() != checksums.Count)
            throw new InvalidDataException("Invalid AccurateRip checksums.");
        List<(int Confidence, uint Crc)>[] records;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var request = ApplicationUserAgent.Get(id.LookupUri, userAgent);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return WithChecksums(VerificationStatus.NotFound, checksums) with { Reason = "disc-not-in-database" };
            if (!response.IsSuccessStatusCode)
                return WithChecksums(VerificationStatus.Unavailable, checksums) with { Reason = $"http-{(int)response.StatusCode}" };
            var bytes = await BoundedResponse.ReadAsync(response.Content, 512 * 1024, timeout.Token).ConfigureAwait(false);
            records = ParseRecords(bytes, id);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
            ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
        {
            return WithChecksums(VerificationStatus.Unavailable, checksums) with
            {
                Reason = ex switch
                {
                    OperationCanceledException => "lookup-timed-out",
                    InvalidDataException => "invalid-database-response",
                    _ => "network-or-response-io"
                }
            };
        }

        return Compare(checksums, records);
    }

    private static List<(int Confidence, uint Crc)>[] ParseRecords(ReadOnlySpan<byte> bytes, AccurateRipDiscId id)
    {
        var length = 13 + 9 * id.Count;
        if (bytes.IsEmpty || bytes.Length % length != 0) throw new InvalidDataException("Invalid AccurateRip response length.");
        var tracks = Enumerable.Range(0, id.Count).Select(_ => new List<(int, uint)>()).ToArray();
        for (var offset = 0; offset < bytes.Length; offset += length)
        {
            var record = bytes.Slice(offset, length);
            if (record[0] != id.Count || BinaryPrimitives.ReadUInt32LittleEndian(record[1..]) != id.OffsetSum ||
                BinaryPrimitives.ReadUInt32LittleEndian(record[5..]) != id.WeightedSum ||
                BinaryPrimitives.ReadUInt32LittleEndian(record[9..]) != id.CddbId)
                throw new InvalidDataException("AccurateRip record refers to a different disc.");
            for (var track = 0; track < id.Count; track++)
            {
                var index = 13 + 9 * track;
                var crc = BinaryPrimitives.ReadUInt32LittleEndian(record[(index + 1)..]);
                if (record[index] != 0 && crc != 0) tracks[track].Add((record[index], crc));
            }
        }
        return tracks;
    }

    private static AccurateRipResult Compare(IReadOnlyList<AccurateRipTrackResult> checksums, List<(int Confidence, uint Crc)>[] records)
    {
        var results = ImmutableArray.CreateBuilder<AccurateRipTrackResult>();
        foreach (var track in checksums)
        {
            var entries = records[track.TrackNumber - 1];
            var confidence = entries.Where(e => e.Crc == track.CrcV1 || e.Crc == track.CrcV2).Sum(e => e.Confidence);
            var status = confidence > 0 ? VerificationStatus.Match :
                entries.Count == 0 ? VerificationStatus.NotFound : VerificationStatus.Mismatch;
            results.Add(track with
            {
                Status = status, Confidence = confidence,
                V1Confidence = entries.Count == 0 ? null : entries.Where(e => e.Crc == track.CrcV1).Sum(e => e.Confidence),
                V2Confidence = entries.Count == 0 ? null : entries.Where(e => e.Crc == track.CrcV2).Sum(e => e.Confidence)
            });
        }
        var overall = results.Any(r => r.Status == VerificationStatus.Mismatch) ? VerificationStatus.Mismatch :
            results.Any(r => r.Status == VerificationStatus.NotFound) ? VerificationStatus.NotFound : VerificationStatus.Match;
        return new(overall, results.ToImmutable(), DateTimeOffset.UtcNow)
        { Reason = overall == VerificationStatus.NotFound ? "track-not-in-database" : overall == VerificationStatus.Mismatch ? "crc-mismatch" : null };
    }

    public static AccurateRipChecksums Compute(TrackReadResult track, int frames, bool first, bool last, CancellationToken token)
    {
        using var file = CdWave.OpenChecked(track, frames, token);
        var (start, end) = ChecksumWindow(frames, first, last);
        var buffer = new byte[64 * 1024];
        return Accumulate(file, file.Position, start, start, end - start, buffer, default, token);
    }

    private static IReadOnlyList<AccurateRipTrackResult> ComputeRip(DiscToc toc, RipResult rip, int shift, CancellationToken token)
    {
        var results = new List<AccurateRipTrackResult>();
        var count = toc.Tracks.Length;
        var offsets = toc.Tracks.Select(t => t.StartLba).Append(toc.LeadOutLba)
            .Select(lba => (lba - toc.Tracks[0].StartLba) * CdWave.FramesPerSector).ToArray();
        var waves = new FileStream?[count];
        var dataOffsets = new long[count];
        var buffer = new byte[64 * 1024];
        try
        {
            foreach (var track in rip.Tracks)
            {
                var i = track.TrackNumber - 1;
                if (i < 0 || i >= count || waves[i] is not null) throw new InvalidDataException("Invalid track number in rip result.");
                var wave = CdWave.OpenChecked(track, offsets[i + 1] - offsets[i], token);
                waves[i] = wave;
                dataOffsets[i] = wave.Position;
            }
            for (var i = 0; i < count; i++)
            {
                if (waves[i] is null) continue;
                var (start, end) = ChecksumWindow(offsets[i + 1] - offsets[i], i == 0, i + 1 == count);
                var sourceStart = offsets[i] + start + shift;
                var sourceEnd = offsets[i] + end + shift;
                var position = start;
                var sums = new AccurateRipChecksums();
                for (var source = 0; source < count && sourceStart < sourceEnd; source++)
                {
                    if (sourceStart >= offsets[source + 1]) continue;
                    if (sourceStart < offsets[source] || waves[source] is not { } wave)
                        throw new InvalidDataException("The required audio frames are missing from the rip.");
                    var frames = Math.Min(sourceEnd, offsets[source + 1]) - sourceStart;
                    sums = Accumulate(wave, dataOffsets[source], sourceStart - offsets[source], position, frames, buffer, sums, token);
                    sourceStart += frames;
                    position += frames;
                }
                if (sourceStart != sourceEnd) throw new InvalidDataException("The required audio frames extend past the rip.");
                results.Add(new(i + 1, VerificationStatus.NotVerified, null, sums.V1, sums.V2));
            }
            return results;
        }
        finally { foreach (var wave in waves) wave?.Dispose(); }
    }

    private static (int Start, int End) ChecksumWindow(int frames, bool first, bool last)
    {
        var start = first ? FirstTrackSkip : 0;
        var end = last ? frames - LastTrackSkip : frames;
        if (start >= end) throw new InvalidDataException("The track is too short for AccurateRip.");
        return (start, end);
    }

    private static AccurateRipChecksums Accumulate(Stream file, long dataOffset, int sourceFrame, int trackPosition, int frames,
        byte[] buffer, AccurateRipChecksums sums, CancellationToken token)
    {
        file.Position = dataOffset + (long)sourceFrame * CdWave.BytesPerFrame;
        while (frames > 0)
        {
            token.ThrowIfCancellationRequested();
            var count = Math.Min(frames, buffer.Length / CdWave.BytesPerFrame);
            var samples = buffer.AsSpan(0, count * CdWave.BytesPerFrame);
            file.ReadExactly(samples);
            sums = AccumulateSamples(samples, trackPosition, sums);
            trackPosition += count;
            frames -= count;
        }
        return sums;
    }

    internal static AccurateRipChecksums AccumulateSamples(ReadOnlySpan<byte> samples, int trackPosition, AccurateRipChecksums sums)
    {
        var (v1, v2) = sums;
        // The weight is the absolute 1-based position in the corrected track.
        for (var i = 0; i < samples.Length; i += CdWave.BytesPerFrame)
        {
            var sample = BinaryPrimitives.ReadUInt32LittleEndian(samples[i..]);
            var product = (ulong)sample * (uint)(++trackPosition);
            v1 = unchecked(v1 + (uint)product);
            v2 = unchecked(v2 + (uint)product + (uint)(product >> 32));
        }
        return new(v1, v2);
    }

    private static AccurateRipResult WithChecksums(VerificationStatus status, IReadOnlyList<AccurateRipTrackResult> tracks) =>
        new(status, [.. tracks.Select(track => track with { Status = status })], DateTimeOffset.UtcNow);

    private static AccurateRipResult Result(VerificationStatus status, RipResult rip) =>
        new(status, rip.Tracks.IsDefaultOrEmpty ? [] :
            [.. rip.Tracks.Select(t => new AccurateRipTrackResult(t.TrackNumber, status, null, null, null))], DateTimeOffset.UtcNow);
}
