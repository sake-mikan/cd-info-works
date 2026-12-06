using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Discs;

namespace CDInfoWorks.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal ICdTrackPlayback? TrackPlayback { get; set; }
    private CancellationTokenSource? playbackCancellation;
    private Task? playbackTask;
    private int playbackRequest;
    private double playbackVolume = 30;
    private bool playbackPaused;
    private bool playbackMuted;
    private int[] playbackOrder = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsPlaying), nameof(PlaybackStatus), nameof(CanPlayPrevious), nameof(CanPlayNext),
        nameof(CanTogglePlayback), nameof(CanSeekPlayback), nameof(ShowPauseIcon), nameof(PlaybackToggleLabel))]
    private int? playingTrackNumber;
    [ObservableProperty]
    private bool playbackFailed;
    [ObservableProperty] private bool shufflePlayback;
    [ObservableProperty] private bool repeatPlayback;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PlaybackTimeText), nameof(PlaybackElapsedSeconds))]
    private TimeSpan playbackElapsed;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PlaybackTimeText), nameof(PlaybackDurationSeconds))]
    private TimeSpan playbackDuration;

    public bool IsPlaying => PlayingTrackNumber is not null;
    public string StopPlaybackLabel => Text("StopPlayback");
    public string PlaybackVolumeLabel => Text("PlaybackVolume");
    public string PlaybackSeekLabel => Text("PlaybackSeek");
    public string ShufflePlaybackLabel => Text("PlaybackShuffle");
    public string RepeatPlaybackLabel => Text("PlaybackRepeat");
    public string PreviousTrackLabel => Text("PlaybackPrevious");
    public string NextTrackLabel => Text("PlaybackNext");
    public string PlaybackToggleLabel => Text(!IsPlaying ? "PlaybackStart" : IsPlaybackPaused ? "PlaybackResume" : "PlaybackPause");
    public string ToggleMuteLabel => Text(IsPlaybackMuted ? "PlaybackUnmute" : "PlaybackMute");
    public string PlaybackErrorLabel => Text("PlaybackFailed");
    public string PlaybackStatus => PlayingTrackNumber is int number ? PlaybackTrackTitle(number) : "";
    public string PlaybackTimeText => $"{(int)PlaybackElapsed.TotalMinutes}:{PlaybackElapsed.Seconds:00} / {(int)PlaybackDuration.TotalMinutes}:{PlaybackDuration.Seconds:00}";
    public double PlaybackElapsedSeconds => PlaybackElapsed.TotalSeconds;
    public double PlaybackDurationSeconds => PlaybackDuration.TotalSeconds;
    public bool CanPlayPrevious => AdjacentTrack(-1) is not null;
    public bool CanPlayNext => AdjacentTrack(1) is not null;
    public bool CanTogglePlayback => IsPlaying || (CanStartPlayback && FirstPlayableTrack is not null);
    public bool CanSeekPlayback => IsPlaying && IsIdle;
    public bool ShowPauseIcon => IsPlaying && !IsPlaybackPaused;
    public bool IsPlaybackPaused
    {
        get => Volatile.Read(ref playbackPaused);
        private set
        {
            if (SetProperty(ref playbackPaused, value))
            {
                OnPropertyChanged(nameof(PlaybackToggleLabel));
                OnPropertyChanged(nameof(ShowPauseIcon));
            }
        }
    }
    public bool IsPlaybackMuted
    {
        get => Volatile.Read(ref playbackMuted);
        private set
        {
            if (SetProperty(ref playbackMuted, value))
                OnPropertyChanged(nameof(ToggleMuteLabel));
        }
    }
    public string PlaybackVolumeText => $"{PlaybackVolume:0}%";
    public double PlaybackVolume
    {
        get => Volatile.Read(ref playbackVolume);
        set
        {
            if (SetProperty(ref playbackVolume, Math.Clamp(value, 0, 100)))
                OnPropertyChanged(nameof(PlaybackVolumeText));
        }
    }

    private bool CanStartPlayback => IsIdle && TrackPlayback is not null && SelectedDrive is not null;
    private TocTrack? FirstPlayableTrack => toc?.Tracks.FirstOrDefault(IsPlayableAudio);
    private static bool IsPlayableAudio(TocTrack track) => track.Kind == TrackKind.Audio && track.StartLba >= 0;

    internal bool CanPlayTrack(int number) => CanStartPlayback &&
        toc?.Tracks.Any(track => track.Number == number && IsPlayableAudio(track)) == true;

    internal Task PlayTrackAsync(int number) => StartPlaybackAsync(number, resetOrder: true);

    internal Task SeekPlaybackAsync(double seconds)
    {
        if (PlayingTrackNumber is not int number || toc is not { } disc || !double.IsFinite(seconds) || !CanPlayTrack(number))
            return Task.CompletedTask;
        var index = number - disc.Tracks[0].Number;
        var lastSector = disc.TrackLengthSectors(index) - 1;
        var sector = Math.Round(Math.Clamp(seconds, 0, PlaybackDurationSeconds) * DiscToc.SectorsPerSecond);
        return StartPlaybackAsync(number, resetOrder: false, startSector: (int)Math.Clamp(sector, 0, lastSector), preservePause: true);
    }

    private string PlaybackTrackTitle(int number)
    {
        var title = Tracks.FirstOrDefault(track => track.Number == number)?.Title.Value;
        return string.IsNullOrWhiteSpace(title) || title == "—" ? FormatText("PlayingTrack", number) : $"{number:00} · {title}";
    }

    private async Task StartPlaybackAsync(int number, bool resetOrder, int startSector = 0, bool preservePause = false)
    {
        if (!CanPlayTrack(number)) return;
        var request = ++playbackRequest;
        var disc = toc!;
        var drive = SelectedDrive!;
        playbackCancellation?.Cancel();
        if (playbackTask is { } previous) await previous;
        if (request != playbackRequest) return;
        if (!CanPlayTrack(number) || !ReferenceEquals(toc, disc) || SelectedDrive?.Id != drive.Id)
        {
            ClearPlayingTrack();
            return;
        }

        using var cancellation = new CancellationTokenSource();
        playbackCancellation = cancellation;
        PlaybackFailed = false;
        if (!preservePause) IsPlaybackPaused = false;
        if (resetOrder) SetPlaybackOrder(disc, number);
        var session = PlayAsync();
        playbackTask = session;
        await session;
        if (ReferenceEquals(playbackTask, session)) playbackTask = null;

        async Task PlayAsync()
        {
            try
            {
                var next = (int?)number;
                var position = startSector;
                while (next is int track)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    var index = track - disc.Tracks[0].Number;
                    PlaybackDuration = TimeSpan.FromSeconds(disc.TrackLengthSectors(index) / (double)DiscToc.SectorsPerSecond);
                    PlaybackElapsed = TimeSpan.FromSeconds(position / (double)DiscToc.SectorsPerSecond);
                    PlayingTrackNumber = track;
                    var activeTrack = true;
                    var controls = new CdPlaybackControls(() => IsPlaybackMuted ? 0 : PlaybackVolume / 100,
                        () => IsPlaybackPaused, new Progress<TimeSpan>(elapsed =>
                        {
                            if (activeTrack && request == playbackRequest && !IsPlaybackPaused)
                                PlaybackElapsed = elapsed < PlaybackDuration ? elapsed : PlaybackDuration;
                        }), position);
                    try { await TrackPlayback!.PlayAsync(drive.Id, disc, track, SwapSampleBytes, controls, cancellation.Token); }
                    finally { activeTrack = false; }
                    position = 0;
                    next = AdjacentTrack(1);
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
            {
                if (!cancellation.IsCancellationRequested)
                {
                    PlaybackFailed = true;
                    Trace("playback.error:" + ex.GetType().Name);
                }
            }
            finally
            {
                playbackCancellation = null;
                if (request == playbackRequest) ClearPlayingTrack();
            }
        }
    }

    private void SetPlaybackOrder(DiscToc disc, int current)
    {
        playbackOrder = disc.Tracks.Where(IsPlayableAudio)
            .Select(track => track.Number).ToArray();
        if (ShufflePlayback)
        {
            var remaining = playbackOrder.Where(track => track != current).ToArray();
            Random.Shared.Shuffle(remaining);
            playbackOrder = [current, .. remaining];
        }
    }

    private int? AdjacentTrack(int step)
    {
        if (PlayingTrackNumber is not int current) return null;
        var index = Array.IndexOf(playbackOrder, current);
        if (index < 0) return null;
        var next = index + step;
        if (next >= 0 && next < playbackOrder.Length) return playbackOrder[next];
        return RepeatPlayback ? playbackOrder[(next + playbackOrder.Length) % playbackOrder.Length] : null;
    }

    partial void OnShufflePlaybackChanged(bool value)
    {
        if (toc is { } disc && PlayingTrackNumber is int current) SetPlaybackOrder(disc, current);
        OnRepeatPlaybackChanged(RepeatPlayback);
    }

    partial void OnRepeatPlaybackChanged(bool value)
    {
        OnPropertyChanged(nameof(CanPlayPrevious));
        OnPropertyChanged(nameof(CanPlayNext));
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task TogglePlaybackAsync()
    {
        if (IsPlaying)
        {
            IsPlaybackPaused = !IsPlaybackPaused;
            return Task.CompletedTask;
        }
        return FirstPlayableTrack is { } track ? PlayTrackAsync(track.Number) : Task.CompletedTask;
    }

    [RelayCommand]
    private void ToggleMute() => IsPlaybackMuted = !IsPlaybackMuted;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PreviousTrackAsync() => AdjacentTrack(-1) is int track ? StartPlaybackAsync(track, resetOrder: false) : Task.CompletedTask;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task NextTrackAsync() => AdjacentTrack(1) is int track ? StartPlaybackAsync(track, resetOrder: false) : Task.CompletedTask;

    [RelayCommand]
    internal void StopPlayback()
    {
        playbackRequest++;
        playbackCancellation?.Cancel();
        PlaybackFailed = false;
        ClearPlayingTrack();
    }

    private void ClearPlayingTrack()
    {
        PlayingTrackNumber = null;
        IsPlaybackPaused = false;
        PlaybackElapsed = TimeSpan.Zero;
        PlaybackDuration = TimeSpan.Zero;
    }

    private async Task FinishPlaybackAsync()
    {
        StopPlayback();
        if (playbackTask is { } previous) await previous;
        playbackTask = null;
    }
}
