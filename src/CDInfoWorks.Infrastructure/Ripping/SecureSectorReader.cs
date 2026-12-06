using System.Collections.Immutable;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Ripping;

namespace CDInfoWorks.Infrastructure.Ripping;

internal sealed class SecureSectorReader(ICdAudioSession session, int firstLba, int endLba, int track,
    DriveReadSettings settings, ImmutableArray<ReadIssue>.Builder issues, CancellationToken token)
{
    internal const int BlockSectors = 16;
    internal const int CacheDistanceSectors = 4096;
    private const int MaximumAttempts = 6;
    private const int SectorBytes = CdWave.BytesPerSector;
    private const int FrameBytes = CdWave.BytesPerFrame;
    private const int AnchorFrames = 64;
    private const int MaximumShiftFrames = 256;
    private readonly byte[] previous = new byte[(BlockSectors + 1) * SectorBytes];
    private readonly byte[] tail = new byte[2 * SectorBytes];
    private readonly byte[] overlap = new byte[(BlockSectors + 3) * SectorBytes];
    private readonly byte[] discard = new byte[BlockSectors * SectorBytes];
    private byte[]? sweep;
    private bool[]? sweepGood;
    private int sweepStart, sweepLength, tailEnd, tailLength;
    private bool c2Unavailable, shortEvictionLogged;

    public void Read(int lba, Span<byte> pcm)
    {
        var sectors = pcm.Length / SectorBytes;
        var anchor = AnchorAt(lba);
        if (!ReadAgreeing(lba, pcm, anchor, useSweep: true))
        {
            if (sectors == 1) throw new IOException($"Audio reads did not agree at LBA {lba}.");
            for (var sector = 0; sector < sectors; sector++)
            {
                var position = lba + sector;
                var data = pcm.Slice(sector * SectorBytes, SectorBytes);
                anchor = AnchorAt(position);
                if (!ReadAgreeing(position, data, anchor, useSweep: false))
                    throw new IOException($"Audio reads did not agree at LBA {position}.");
                RememberTail(position, data);
            }
            Issue(lba, sectors, "read-recovered-by-sector");
        }
        RememberTail(lba, pcm);

        ReadOnlySpan<byte> AnchorAt(int position)
        {
            if (!settings.AlignReadOverlaps || position <= firstLba || position > tailEnd) return [];
            var byteOffset = (position - (tailEnd - tailLength / SectorBytes)) * SectorBytes;
            var size = AnchorFrames * FrameBytes;
            return byteOffset >= size && byteOffset <= tailLength ? tail.AsSpan(byteOffset - size, size) : [];
        }
    }

    public void SeparateEdgeReads()
    {
        if (settings.EvictDriveCache) Evict(firstLba, firstLba, CacheDistanceSectors);
    }

    private void RememberTail(int lba, ReadOnlySpan<byte> data)
    {
        if (!settings.AlignReadOverlaps) return;
        var length = Math.Min(data.Length, tail.Length);
        var keep = lba == tailEnd ? Math.Min(tailLength, tail.Length - length) : 0;
        tail.AsSpan(tailLength - keep, keep).CopyTo(tail);
        data[^length..].CopyTo(tail.AsSpan(keep));
        tailLength = keep + length;
        tailEnd = lba + data.Length / SectorBytes;
    }

    private bool ReadAgreeing(int lba, Span<byte> current, ReadOnlySpan<byte> anchor, bool useSweep)
    {
        var sectors = current.Length / SectorBytes;
        var reference = previous.AsSpan(0, current.Length);
        var hasPrevious = useSweep && settings.EvictDriveCache && CopySweep(lba, reference, anchor);
        var attempts = hasPrevious ? 1 : 0;
        var sweepSeparated = hasPrevious;
        var disagreed = false;
        var matched = false;
        var ioError = false;
        try
        {
            while (attempts < MaximumAttempts)
            {
                token.ThrowIfCancellationRequested();
                if (settings.EvictDriveCache && attempts > 0 && !sweepSeparated)
                {
                    // Evict outside the entire read (including the overlap when alignment is enabled).
                    Evict(Math.Max(firstLba, lba - 1), Math.Min(endLba, lba + sectors + 1), CacheDistanceSectors);
                }
                sweepSeparated = false;
                attempts++;
                try
                {
                    if (!ReadAligned(lba, current, anchor))
                    {
                        Issue(lba, sectors, "read-sync-anchor-unmatched", attempts);
                        hasPrevious = false;
                        continue;
                    }
                }
                catch (IOException ex) when (IsRetriable(ex))
                {
                    if (ex is C2ReadException) Issue(lba, sectors, "read-c2-suspect", attempts);
                    else ioError = true;
                    hasPrevious = false;
                    continue;
                }
                if (hasPrevious && current.SequenceEqual(reference)) return matched = true;
                disagreed |= hasPrevious;
                current.CopyTo(reference);
                hasPrevious = true;
            }
            return false;
        }
        finally
        {
            if (attempts > 2) Issue(lba, sectors, "read-retried", attempts);
            if (disagreed) Issue(lba, sectors, "read-disagreed", attempts);
            if (ioError) Issue(lba, sectors, "read-io-error", attempts);
            if (!matched && !token.IsCancellationRequested)
                Issue(lba, sectors, useSweep && sectors > 1 ? "read-block-unresolved" : "read-failed", attempts);
        }
    }

    private bool ReadAligned(int lba, Span<byte> current, ReadOnlySpan<byte> anchor)
    {
        if (anchor.IsEmpty)
        {
            ReadClean(lba, current);
            return true;
        }
        var sectors = current.Length / SectorBytes;
        var after = lba + sectors < endLba ? SectorBytes : 0;
        var extended = overlap.AsSpan(0, SectorBytes + current.Length + after);
        ReadClean(lba - 1, extended);
        var nominal = SectorBytes - anchor.Length;
        var actual = nominal;
        if (!extended.Slice(nominal, anchor.Length).SequenceEqual(anchor))
        {
            actual = -1;
            var max = Math.Min(nominal + MaximumShiftFrames * FrameBytes, extended.Length - anchor.Length - current.Length);
            for (var i = nominal - MaximumShiftFrames * FrameBytes; i <= max; i += FrameBytes)
            {
                if (!extended.Slice(i, anchor.Length).SequenceEqual(anchor)) continue;
                if (actual != -1) return false;
                actual = i;
            }
            if (actual == -1) return false;
            Issue(lba, sectors, "read-sync-adjusted");
        }
        extended.Slice(actual + anchor.Length, current.Length).CopyTo(current);
        return true;
    }

    private void ReadClean(int lba, Span<byte> pcm)
    {
        token.ThrowIfCancellationRequested();
        if (settings.UseC2Pointers && !c2Unavailable)
        {
            Span<bool> suspect = stackalloc bool[pcm.Length / SectorBytes];
            if (session.TryReadWithC2(lba, pcm, suspect, token))
            {
                if (suspect.Contains(true)) throw new C2ReadException();
                return;
            }
            c2Unavailable = true;
            Issue(lba, pcm.Length / SectorBytes, "read-c2-unavailable");
        }
        session.ReadSectors(lba, pcm, token);
    }

    private bool CopySweep(int lba, Span<byte> target, ReadOnlySpan<byte> anchor)
    {
        var count = target.Length / SectorBytes;
        if (sweep is null || lba < sweepStart || lba + count > sweepStart + sweepLength)
        {
            sweepStart = lba;
            sweepLength = Math.Min(endLba - lba, CacheDistanceSectors + 2 * BlockSectors);
            sweep ??= new byte[(CacheDistanceSectors + 2 * BlockSectors) * SectorBytes];
            sweepGood ??= new bool[sweep.Length / SectorBytes];
            var cleanSectors = 0;
            for (var i = 0; i < sweepLength; i += BlockSectors)
            {
                var size = Math.Min(BlockSectors, sweepLength - i);
                var valid = true;
                try { ReadClean(sweepStart + i, sweep.AsSpan(i * SectorBytes, size * SectorBytes)); }
                catch (IOException ex) when (IsRetriable(ex)) { valid = false; }
                sweepGood.AsSpan(i, size).Fill(valid);
                if (valid) cleanSectors += size;
            }
            Evict(sweepStart, sweepStart + sweepLength, CacheDistanceSectors + BlockSectors - cleanSectors);
        }
        var relative = lba - sweepStart;
        var good = sweepGood!;
        if (good.AsSpan(relative, count).Contains(false)) return false;
        if (!anchor.IsEmpty && (relative == 0 || !good[relative - 1] ||
            !sweep.AsSpan(relative * SectorBytes - anchor.Length, anchor.Length).SequenceEqual(anchor))) return false;
        sweep.AsSpan(relative * SectorBytes, target.Length).CopyTo(target);
        return true;
    }

    private void Evict(int excludeStart, int excludeEnd, int remaining)
    {
        if (remaining <= 0) return;
        if (excludeStart - firstLba >= endLba - excludeEnd)
        {
            ReadAway(firstLba, excludeStart);
            ReadAway(excludeEnd, endLba);
        }
        else
        {
            ReadAway(excludeEnd, endLba);
            ReadAway(firstLba, excludeStart);
        }
        if (remaining > 0 && !shortEvictionLogged)
        {
            shortEvictionLogged = true;
            Issue(excludeStart, excludeEnd - excludeStart, "cache-eviction-incomplete");
        }

        void ReadAway(int begin, int end)
        {
            for (var position = begin; position < end && remaining > 0;)
            {
                token.ThrowIfCancellationRequested();
                var count = Math.Min(BlockSectors, Math.Min(remaining, end - position));
                try
                {
                    session.ReadSectors(position, discard.AsSpan(0, count * SectorBytes), token);
                    remaining -= count;
                }
                catch (IOException ex) when (IsRetriable(ex)) { }
                position += count;
            }
        }
    }

    private static bool IsRetriable(IOException ex) => ex is not CdDriveException error ||
        error.Error is CdDriveError.IoFailure or CdDriveError.Timeout or CdDriveError.Busy;

    private void Issue(int lba, int sectors, string code, int? attempts = null) =>
        issues.Add(new(track, lba, sectors, code) { Attempts = attempts });

    private sealed class C2ReadException : IOException { }
}
