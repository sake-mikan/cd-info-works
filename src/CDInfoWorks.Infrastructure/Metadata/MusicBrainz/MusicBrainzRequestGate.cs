namespace CDInfoWorks.Infrastructure.Metadata.MusicBrainz;

public interface IMusicBrainzClock
{
    DateTimeOffset UtcNow { get; }
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

public sealed class MusicBrainzClock : IMusicBrainzClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) => Task.Delay(delay, cancellationToken);
}

/// <summary>Shared by all providers in the process, including retries and release lookups.</summary>
public sealed class MusicBrainzRequestGate(IMusicBrainzClock clock)
{
    public static MusicBrainzRequestGate Shared { get; } = new(new MusicBrainzClock());
    private readonly SemaphoreSlim mutex = new(1, 1);
    private DateTimeOffset nextRequest;
    public IMusicBrainzClock Clock { get; } = clock;

    public async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
    {
        await mutex.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (nextRequest > Clock.UtcNow)
                await Clock.DelayAsync(nextRequest - Clock.UtcNow, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            nextRequest = Clock.UtcNow.AddSeconds(1);
            return new Lease(mutex);
        }
        catch { mutex.Release(); throw; }
    }

    // Called only while holding the lease. Persists even when retries are exhausted/cancelled.
    public void DeferUntil(DateTimeOffset time)
    {
        if (time > nextRequest) nextRequest = time;
    }

    private sealed class Lease(SemaphoreSlim mutex) : IDisposable
    {
        private bool disposed;
        public void Dispose() { if (!disposed) { disposed = true; mutex.Release(); } }
    }
}
