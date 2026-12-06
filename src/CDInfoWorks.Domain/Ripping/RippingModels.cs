using System.Collections.Immutable;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Domain.Ripping;

public enum RipStatus { NotStarted, InProgress, Completed, Cancelled, Failed }
public enum RipProgressStage { Reading, Encoding, WritingTags, Saving }
public enum VerificationStatus { NotVerified, Match, Mismatch, NotFound, Unavailable }
public sealed record DriveReadSettings(int? ReadOffsetSamples, bool UseC2Pointers = false)
{
    public const int MaximumOffsetSamples = 2939;
    public bool SwapSampleBytes { get; init; }
    public bool EvictDriveCache { get; init; }
    public bool AlignReadOverlaps { get; init; }
    public bool OverreadDiscEdges { get; init; }
    public bool DetectCueIndexes { get; init; }
}
public sealed record RipRequest(DriveId Drive, DiscToc Toc, ImmutableArray<int> TrackNumbers, DriveReadSettings Settings, string WorkingDirectory)
{
    public string? DriveName { get; init; }
    public bool IndependentTest { get; init; }
    public bool AutoVerify { get; init; }
    public bool SaveAlbumLogs { get; init; }
    public IReadOnlyDictionary<int, AudioTagChange>? TrackTags { get; init; }
}
public sealed record RipProgress(int TrackNumber, long SectorsRead, long TotalSectors)
{
    public RipProgressStage Stage { get; init; }
    public bool TrackComplete { get; init; }
    public bool TestPass { get; init; }
}
public sealed record ReadIssue(int TrackNumber, int StartLba, int SectorCount, string Code)
{
    public int? Attempts { get; init; }
}
public sealed record TrackReadResult(int TrackNumber, string PcmPath, string Sha256, long Samples, ImmutableArray<ReadIssue> Issues);
public sealed record RipResult(RipStatus Status, ImmutableArray<TrackReadResult> Tracks, string LogPath)
{
    public int? AppliedReadOffsetSamples { get; init; }
    public int? VerificationReadOffsetSamples { get; init; }
    public string? QualityLogPath { get; init; }
    public string? DriveName { get; init; }
    public DriveReadSettings? ReadSettings { get; init; }
    public ImmutableArray<IndependentTrackResult> IndependentResults { get; init; } = [];
}
public sealed record IndependentTrackResult(int TrackNumber, string TestSha256, string CopySha256, bool Match);
// Completion is not an accuracy verdict. A local hash is not AccurateRip verification.
public sealed record AccurateRipTrackResult(int TrackNumber, VerificationStatus Status, int? Confidence, uint? CrcV1, uint? CrcV2)
{
    public int? V1Confidence { get; init; }
    public int? V2Confidence { get; init; }
}
public sealed record AccurateRipResult(VerificationStatus Status, ImmutableArray<AccurateRipTrackResult> Tracks, DateTimeOffset CheckedAt)
{
    public string? Reason { get; init; }
}
