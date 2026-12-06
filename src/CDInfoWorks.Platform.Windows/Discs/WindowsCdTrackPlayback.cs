using System.Buffers.Binary;
using System.Runtime.ExceptionServices;
using System.Runtime.Versioning;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Discs;
using NAudio;
using NAudio.Wave;

namespace CDInfoWorks.Platform.Windows.Discs;

[SupportedOSPlatform("windows")]
public sealed class WindowsCdTrackPlayback(ICdAudioSource source) : ICdTrackPlayback
{
    public Task PlayAsync(DriveId drive, DiscToc disc, int trackNumber, bool swapSampleBytes, CdPlaybackControls controls, CancellationToken token) =>
        Task.Run(async () =>
        {
            const int sectorBytes = 2352;
            var index = Array.FindIndex(disc.Tracks.ToArray(), track => track.Number == trackNumber);
            if (index < 0 || disc.Tracks[index] is not { Kind: TrackKind.Audio, StartLba: >= 0 } track)
                throw new NotSupportedException("The selected track does not contain readable CD audio.");
            var nextLba = index + 1 < disc.Tracks.Length ? disc.Tracks[index + 1].StartLba : disc.LeadOutLba;
            var startSector = Math.Clamp(controls.StartSector, 0, nextLba - track.StartLba - 1);
            var startTime = TimeSpan.FromSeconds(startSector / (double)DiscToc.SectorsPerSecond);
            using var session = source.Open(drive, token);
            var current = session.ReadToc(token);
            if (current.LeadOutLba != disc.LeadOutLba || !current.Tracks.SequenceEqual(disc.Tracks))
                throw new InvalidDataException("The disc changed before playback.");

            try
            {
                using var player = new WaveOut { BufferMilliseconds = 160, NumberOfBuffers = 3 };
                var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                player.PlaybackStopped += (_, args) =>
                {
                    if (args.Exception is { } error) stopped.TrySetException(error);
                    else stopped.TrySetResult();
                };
                var pcm = new TrackPcm(session, track.StartLba + startSector, nextLba, sectorBytes, swapSampleBytes, controls.Volume, token);
                player.Init(pcm);
                // Seeking a paused track must leave the new output buffer silent until playback resumes.
                while (controls.IsPaused())
                    await Task.Delay(50, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                player.Play();
                try
                {
                    var paused = false;
                    while (!stopped.Task.IsCompleted)
                    {
                        token.ThrowIfCancellationRequested();
                        var requested = controls.IsPaused();
                        if (requested != paused && player.PlaybackState != PlaybackState.Stopped)
                        {
                            if (requested) player.Pause();
                            else player.Play();
                            paused = requested;
                        }
                        if (!paused && !stopped.Task.IsCompleted)
                            controls.Position.Report(startTime +
                                TimeSpan.FromSeconds(player.GetPosition() / (double)pcm.WaveFormat.AverageBytesPerSecond));
                        await Task.WhenAny(stopped.Task, Task.Delay(125, token)).ConfigureAwait(false);
                    }
                    await stopped.Task.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    player.Stop();
                    // Wait for the audio thread to release the session after its current disk read.
                    await stopped.Task.ConfigureAwait(false);
                    throw;
                }
                token.ThrowIfCancellationRequested();
                if (pcm.ReadError is { } error) ExceptionDispatchInfo.Throw(error);
            }
            catch (MmException ex) { throw new IOException("The audio output device could not play the track.", ex); }
        }, token);

    private sealed class TrackPcm(ICdAudioSession session, int startLba, int endLba, int sectorBytes, bool swapSampleBytes,
        Func<double> volume, CancellationToken token) : IWaveProvider
    {
        private readonly byte[] sectors = new byte[16 * sectorBytes];
        private int lba = startLba;
        private int consumed;
        private int available;

        public WaveFormat WaveFormat { get; } = new(44100, 16, 2);
        internal Exception? ReadError { get; private set; }

        public int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public int Read(Span<byte> destination)
        {
            if (token.IsCancellationRequested || ReadError is not null) return 0;
            try { return ReadPcm(destination); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return 0; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ReadError = ex;
                return 0;
            }
        }

        private int ReadPcm(Span<byte> destination)
        {
            var count = destination.Length;
            if (count % WaveFormat.BlockAlign != 0) throw new InvalidDataException("Unaligned audio output buffer.");
            var written = 0;
            while (written < count)
            {
                if (consumed == available)
                {
                    var read = Math.Min(16, endLba - lba);
                    if (read == 0) break;
                    available = read * sectorBytes;
                    session.ReadSectors(lba, sectors.AsSpan(0, available), token);
                    lba += read;
                    consumed = 0;
                }
                var copy = Math.Min(count - written, available - consumed);
                sectors.AsSpan(consumed, copy).CopyTo(destination[written..]);
                consumed += copy;
                written += copy;
            }
            var gain = Math.Clamp(volume(), 0, 1);
            for (var position = 0; position < written; position += sizeof(short))
            {
                var sample = destination[position..];
                var value = swapSampleBytes ? BinaryPrimitives.ReadInt16BigEndian(sample) : BinaryPrimitives.ReadInt16LittleEndian(sample);
                BinaryPrimitives.WriteInt16LittleEndian(sample, (short)(value * gain));
            }
            return written;
        }
    }
}
