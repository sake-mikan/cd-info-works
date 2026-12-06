using CDInfoWorks.Domain.Discs;

namespace CDInfoWorks.Application.Abstractions;

public interface ICdAudioSource
{
    ICdAudioSession Open(DriveId drive, CancellationToken cancellationToken);
}

public interface ICdAudioSession : IDisposable
{
    DiscToc ReadToc(CancellationToken cancellationToken);
    // One 2352-byte sector contains 588 interleaved stereo PCM frames.
    void ReadSectors(int startLba, Span<byte> destination, CancellationToken cancellationToken);
    bool TryReadWithC2(int startLba, Span<byte> destination, Span<bool> suspectSectors, CancellationToken token) => false;
    bool TryReadDiscEdge(int startLba, Span<byte> destination, CancellationToken token) => false;
    (int Track, int Index)? ReadTrackIndex(int lba, CancellationToken token) => null;
}

public interface ICdTrackPlayback
{
    Task PlayAsync(DriveId drive, DiscToc disc, int trackNumber, bool swapSampleBytes, CdPlaybackControls controls, CancellationToken token);
}

public sealed record CdPlaybackControls(Func<double> Volume, Func<bool> IsPaused, IProgress<TimeSpan> Position, int StartSector = 0);
