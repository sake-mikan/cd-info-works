using System.Collections.Immutable;
using System.Text.Json;
using System.Threading.Channels;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Desktop.ViewModels;
using CDInfoWorks.Desktop.Localization;
using System.Globalization;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Domain.Ripping;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Metadata.MusicBrainz;

namespace CDInfoWorks.Tests;

public sealed class MetadataSearchViewModelTests
{
    [Fact]
    public async Task PlaybackControlsPresetVolumeStartPauseMuteAndSwitchTracksWithoutOverlappingReads()
    {
        var vm = new MainWindowViewModel(new Drives(), () => new Provider(), DiscIdentifiers.MusicBrainz);
        var tracks = Channel.CreateUnbounded<(int Number, CdPlaybackControls Controls)>();
        var playback = new PlaybackFixture(tracks.Writer);
        vm.TrackPlayback = playback;
        Assert.Equal(30, vm.PlaybackVolume);
        Assert.False(vm.CanTogglePlayback);
        Assert.False(vm.CanSeekPlayback);
        vm.PlaybackVolume = 42;
        await vm.RefreshDrivesCommand.ExecuteAsync(null);
        Assert.True(vm.CanTogglePlayback);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var started = vm.TogglePlaybackCommand.ExecuteAsync(null);
        try
        {
            var first = await tracks.Reader.ReadAsync(deadline.Token);
            Assert.Equal(1, first.Number);
            Assert.Equal(0.42, first.Controls.Volume(), 2);
            Assert.True(vm.CanSeekPlayback);
            await vm.TogglePlaybackCommand.ExecuteAsync(null);
            Assert.True(first.Controls.IsPaused());
            vm.ToggleMuteCommand.Execute(null);
            Assert.Equal(0, first.Controls.Volume());

            var moved = vm.NextTrackCommand.ExecuteAsync(null);
            var second = await tracks.Reader.ReadAsync(deadline.Token);
            Assert.Equal(2, second.Number);
            Assert.False(second.Controls.IsPaused());
            Assert.Equal(1, playback.Active);
            vm.StopPlaybackCommand.Execute(null);
            await moved.WaitAsync(deadline.Token);
            Assert.False(vm.IsPlaying);
            Assert.True(vm.CanTogglePlayback);
            Assert.False(vm.CanSeekPlayback);
            Assert.Equal(0, vm.PlaybackElapsedSeconds);
            Assert.Equal(0, vm.PlaybackDurationSeconds);
        }
        finally
        {
            vm.StopPlayback();
            await started;
        }
    }

    [Fact]
    public async Task SeekingRestartsAtTheRequestedSectorAndKeepsPauseAndTrackOrder()
    {
        var vm = await Ready(new Provider());
        var tracks = Channel.CreateUnbounded<(int Number, CdPlaybackControls Controls)>();
        var playback = new PlaybackFixture(tracks.Writer);
        vm.TrackPlayback = playback;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var started = vm.PlayTrackAsync(1);
        try
        {
            var first = await tracks.Reader.ReadAsync(deadline.Token);
            Assert.Equal(0, first.Controls.StartSector);
            await vm.TogglePlaybackCommand.ExecuteAsync(null);
            var seek = vm.SeekPlaybackAsync(80);
            var middle = await tracks.Reader.ReadAsync(deadline.Token);
            Assert.Equal(1, middle.Number);
            Assert.Equal(6000, middle.Controls.StartSector);
            Assert.Equal(80, vm.PlaybackElapsedSeconds);
            Assert.True(middle.Controls.IsPaused());
            Assert.Equal(1, playback.Active);

            await vm.TogglePlaybackCommand.ExecuteAsync(null);
            Assert.False(middle.Controls.IsPaused());
            var seekToEnd = vm.SeekPlaybackAsync(double.MaxValue);
            var end = await tracks.Reader.ReadAsync(deadline.Token);
            Assert.Equal(1, end.Number);
            Assert.Equal(16284, end.Controls.StartSector);
            Assert.False(end.Controls.IsPaused());
            await seek.WaitAsync(deadline.Token);

            var advance = vm.NextTrackCommand.ExecuteAsync(null);
            var next = await tracks.Reader.ReadAsync(deadline.Token);
            Assert.Equal(2, next.Number);
            Assert.Equal(0, next.Controls.StartSector);
            await seekToEnd.WaitAsync(deadline.Token);
            vm.StopPlayback();
            await advance.WaitAsync(deadline.Token);
        }
        finally
        {
            vm.StopPlayback();
            await started;
        }
    }

    private sealed class PlaybackFixture(ChannelWriter<(int, CdPlaybackControls)> tracks) : ICdTrackPlayback
    {
        public int Active { get; private set; }

        public async Task PlayAsync(DriveId drive, DiscToc disc, int trackNumber, bool swapSampleBytes, CdPlaybackControls controls, CancellationToken token)
        {
            Active++;
            tracks.TryWrite((trackNumber, controls));
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            finally { Active--; }
        }
    }

    private sealed class Drives : ICdDriveService
    {
        public int Calls { get; private set; }
        public IReadOnlyList<CdDrive> Available { get; init; } = [new(new("E:"), "Test optical drive", null, null)];
        public List<DriveId> ReadAttempts { get; } = [];
        public Func<DriveId, CancellationToken, Task<DiscToc>>? Read { get; init; }
        public Task<IReadOnlyList<CdDrive>> DetectAsync(CancellationToken token)
        { Calls++; return Task.FromResult(Available); }
        public Task<DiscToc> ReadTocAsync(DriveId drive, CancellationToken token)
        { Calls++; ReadAttempts.Add(drive); return Read?.Invoke(drive, token) ?? Task.FromResult(MusicBrainzFixtures.Toc()); }
    }
    private sealed class Provider(string id = MetadataProviderIds.MusicBrainz) : IMetadataProvider
    {
        public ProviderDescriptor Descriptor { get; } = new(id, new(true, false, false, false));
        public Func<CancellationToken, Task<IReadOnlyList<MetadataCandidate>>> Search { get; set; } = _ => Task.FromResult(Candidates());
        public Task<IReadOnlyList<MetadataCandidate>> SearchAsync(MetadataQuery query, CancellationToken token) => Search(token);
    }
    private sealed class Ripper : ISecureRipper
    {
        public Task<RipResult> RipAsync(RipRequest request, IProgress<RipProgress>? progress, CancellationToken cancellationToken) =>
            Task.FromResult(new RipResult(RipStatus.Completed,
                [.. request.TrackNumbers.Select(number => new TrackReadResult(number, "", "", 1, []))],
                Path.Combine(request.WorkingDirectory, "rip.json"))
                { AppliedReadOffsetSamples = request.Settings.ReadOffsetSamples });
    }
    private sealed class Verifier : IAccurateRipVerifier
    {
        public int Calls { get; private set; }
        public Task<AccurateRipResult> VerifyAsync(DiscToc toc, RipResult rip, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new AccurateRipResult(VerificationStatus.Unavailable,
                [new(1, VerificationStatus.Unavailable, null, 1, 2)], DateTimeOffset.UtcNow));
        }
        public Task<AccurateRipResult> VerifyChecksumsAsync(DiscToc toc, IReadOnlyList<AccurateRipTrackResult> checksums,
            CancellationToken cancellationToken) => throw new InvalidOperationException("Expected WAV verification.");
    }
    private static IReadOnlyList<MetadataCandidate> Candidates() => new[] { MusicBrainzFixtures.Release1, MusicBrainzFixtures.Release2 }.Select(id =>
    {
        using var json = JsonDocument.Parse(MusicBrainzFixtures.Release(id));
        return Assert.Single(MusicBrainzMapper.MapRelease(json.RootElement, id, MusicBrainzFixtures.DiscId, [1], DateTimeOffset.UtcNow));
    }).ToArray();
    private static async Task<MainWindowViewModel> Ready(Provider provider)
    {
        var vm = new MainWindowViewModel(new Drives(), () => provider, DiscIdentifiers.MusicBrainz);
        await vm.RefreshDrivesCommand.ExecuteAsync(null);
        return vm;
    }

    [Fact]
    public async Task RefreshAndPlayerPollingKeepTheSelectedDriveWhenBothDrivesHaveDiscs()
    {
        var first = new CdDrive(new("D:"), "First drive", null, null);
        var second = new CdDrive(new("E:"), "Second drive", null, null);
        var firstDisc = MusicBrainzFixtures.Toc();
        var secondDisc = new DiscToc(firstDisc.Tracks, firstDisc.LeadOutLba + 300);
        var drives = new Drives
        {
            Available = [first, second],
            Read = (id, _) => Task.FromResult(id == first.Id ? firstDisc : secondDisc)
        };
        var model = new MainWindowViewModel(drives, () => new Provider(), DiscIdentifiers.MusicBrainz);

        await model.RefreshDrivesCommand.ExecuteAsync(null);
        Assert.Equal(first, model.SelectedDrive);
        model.SelectedDrive = second;
        Assert.Empty(model.DiscId);
        Assert.True(await model.ReloadPlayerMetadataAsync());
        Assert.Equal(second, model.SelectedDrive);
        Assert.Equal(DiscIdentifiers.MusicBrainz(secondDisc), model.DiscId);
        await model.RefreshDrivesCommand.ExecuteAsync(null);
        Assert.Equal(second, model.SelectedDrive);
        Assert.Equal([first.Id, second.Id, second.Id], drives.ReadAttempts);
    }

    [Fact]
    public void ConstructionDoesNotAccessDeviceOrNetwork()
    {
        var drives = new Drives();
        var vm = new MainWindowViewModel(drives, () => throw new Exception(), DiscIdentifiers.MusicBrainz);
        Assert.Equal(0, drives.Calls);
        Assert.False(vm.SearchCommand.CanExecute(null));
        Assert.False(vm.ReadDiscCommand.CanExecute(null));
        Assert.Empty(vm.Candidates);
    }

    [Theory]
    [InlineData(true, "+6", 1, "VerifyUnavailable")]
    [InlineData(true, "", 0, "VerifyOffsetMissing")]
    [InlineData(false, "+6", 0, "VerifyAutoDisabled")]
    public async Task AutomaticVerificationPreservesSavedState(bool enabled, string offset, int expectedCalls, string? status)
    {
        var verifier = new Verifier();
        var root = Path.GetTempPath();
        var vm = new MainWindowViewModel(new Drives(), () => new Provider(), DiscIdentifiers.MusicBrainz,
            ripper: new Ripper(), verifier: verifier, selectFolder: _ => Task.FromResult<string?>(root))
            { AutoVerify = enabled, ExportFormatIndex = 4 };
        await vm.RefreshDrivesCommand.ExecuteAsync(null);
        vm.ReadOffset = offset;
        await vm.StartRipCommand.ExecuteAsync(null);
        Assert.Equal(RippingFeatures.AccurateRip ? expectedCalls : 0, verifier.Calls);
        Assert.Equal(Path.GetDirectoryName(Path.Combine(root, "rip.json")), vm.OutputFolder);
        var statusKey = !RippingFeatures.AccurateRip ? "StatusWavSaved" :
            offset.Length > 0 ? "StatusRipped" : "StatusRippedWithoutOffset";
        Assert.Equal(UiStrings.Get(statusKey, CultureInfo.CurrentUICulture), vm.Status);
        Assert.Equal(!RippingFeatures.AccurateRip || status is null ? "" : UiStrings.Get(status, CultureInfo.CurrentUICulture), vm.VerificationSummary);
        Assert.Equal(RippingFeatures.AccurateRip && offset.Length > 0, vm.VerifyCommand.CanExecute(null));
    }

    [Fact]
    public async Task LookupStartsBothProvidersAndKeepsSuccessfulResultsWhenTheOtherFails()
    {
        var startedMusicBrainz = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var startedFreedb = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingMusicBrainz = new TaskCompletionSource<IReadOnlyList<MetadataCandidate>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingFreedb = new TaskCompletionSource<IReadOnlyList<MetadataCandidate>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var musicbrainz = new Provider { Search = _ => { startedMusicBrainz.SetResult(); return pendingMusicBrainz.Task; } };
        var freedb = new Provider(MetadataProviderIds.FreedbJapanese) { Search = _ => { startedFreedb.SetResult(); return pendingFreedb.Task; } };
        var vm = new MainWindowViewModel(new Drives(), () => musicbrainz, DiscIdentifiers.MusicBrainz,
            freedbProvider: freedb) { AutoLookupMusicBrainz = true, AutoLookupFreedb = true };
        var work = vm.RefreshDrivesCommand.ExecuteAsync(null);
        await Task.WhenAll(startedMusicBrainz.Task, startedFreedb.Task).WaitAsync(TimeSpan.FromSeconds(5));
        pendingMusicBrainz.SetException(new MetadataProviderException(MetadataProviderError.Network));
        var record = Candidates()[0] with { Source = new(MetadataProviderIds.FreedbJapanese, "rock/fixture", null, DateTimeOffset.UtcNow) };
        pendingFreedb.SetResult([record]);
        await work;
        Assert.Equal(record, Assert.Single(vm.Candidates).Candidate);
        Assert.False(vm.Candidates[0].IsChecked);
        Assert.Contains(UiStrings.Get("AutoLookupFailed", CultureInfo.CurrentUICulture), vm.Status);
    }

    [Theory]
    [InlineData(true, false, MetadataProviderIds.MusicBrainz)]
    [InlineData(false, true, MetadataProviderIds.FreedbJapanese)]
    public async Task AutomaticLookupRespectsEachProviderSetting(bool useMusicBrainz, bool useFreedb, string expected)
    {
        var called = new List<string>();
        Provider Create(string id) => new(id)
        {
            Search = _ =>
            {
                called.Add(id);
                return Task.FromResult<IReadOnlyList<MetadataCandidate>>([]);
            }
        };
        var vm = new MainWindowViewModel(new Drives(), () => Create(MetadataProviderIds.MusicBrainz),
            DiscIdentifiers.MusicBrainz, freedbProvider: Create(MetadataProviderIds.FreedbJapanese))
        { AutoLookupMusicBrainz = useMusicBrainz, AutoLookupFreedb = useFreedb };
        await vm.RefreshDrivesCommand.ExecuteAsync(null);
        Assert.Equal(expected, Assert.Single(called));
    }

    [Fact]
    public async Task SuggestionUsesIndependentSourceVotesAndKeepsManualEditsOnRefresh()
    {
        var vm = await Ready(new Provider());
        vm.SuggestMetadata = true;
        var original = Candidates()[0];
        var field = new FieldKey(MetadataField.TrackTitle, 1);
        MetadataCandidate Supply(string provider, string value) => original with
        {
            Id = Guid.NewGuid(), Source = new(provider, "fixture", null, DateTimeOffset.UtcNow),
            Fields = original.Fields.SetItem(field, value)
        };
        var mb = Supply(MetadataProviderIds.MusicBrainz, "別表記");
        var player = Supply(PlayerDiscData.ProviderId, "一致した曲名");
        var freedb = Supply(MetadataProviderIds.FreedbJapanese, "一致した曲名");
        foreach (var row in new[] { mb, player, freedb }) vm.Candidates.Add(new(row) { IsChecked = true });
        var cell = vm.Tracks[0].Title;
        Assert.False(cell.NeedsChoice);
        Assert.True(cell.ReviewRecommended);
        Assert.Null(cell.Selected);
        Assert.Equal("一致した曲名", cell.Recommendation!.Value);
        Assert.Equal(2, cell.Badges.Count);
        Assert.Equal(2, cell.SourceMarks.Count(mark => mark.Agrees));
        Assert.Contains("一致した曲名", vm.TagPreviewText);
        cell.EditText = "確認した表記";
        cell.ApplyEditCommand.Execute(null);
        Assert.False(cell.NeedsChoice);
        vm.Candidates.Remove(vm.Candidates[0]);
        vm.Candidates.Add(new(mb with { Id = Guid.NewGuid() }) { IsChecked = true });
        Assert.True(vm.Tracks[0].Title.IsManual);
        Assert.Equal("確認した表記", vm.Tracks[0].Title.Value);
        Assert.Contains("確認した表記", vm.TagPreviewText);
    }

    [Fact]
    public async Task ConfirmMajorityCommitsAllSuggestedFieldsAndPreservesManualPicksAndTies()
    {
        var vm = await Ready(new Provider());
        vm.SuggestMetadata = true;
        var original = Candidates()[0];
        var genre = new FieldKey(MetadataField.Genre);
        var albumArtist = new FieldKey(MetadataField.AlbumArtist);
        var albumTitle = new FieldKey(MetadataField.AlbumTitle);
        var catalog = new FieldKey(MetadataField.CatalogNumber);
        var title = new FieldKey(MetadataField.TrackTitle, 1);
        var artist = new FieldKey(MetadataField.TrackArtist, 1);
        var composer = new FieldKey(MetadataField.Composer, 1);
        MetadataCandidate Supply(string provider, string record, bool majority) => original with
        {
            Id = Guid.NewGuid(),
            Source = new(provider, record, null, DateTimeOffset.UtcNow),
            Fields = original.Fields.SetItem(genre, majority ? "Anime" : "Rock").SetItem(catalog, record)
                .SetItem(albumTitle, majority ? "多数派のアルバム名" : "別のアルバム名")
                .SetItem(albumArtist, majority ? "多数派のアルバムアーティスト" : "別のアルバムアーティスト")
                .SetItem(title, majority ? "多数派の曲名" : "別表記")
                .SetItem(artist, majority ? "多数派の歌手" : "別の歌手")
                .SetItem(composer, majority ? "多数派の作曲者" : "別の作曲者")
        };
        vm.Candidates.Add(new(Supply(MetadataProviderIds.MusicBrainz, "musicbrainz", false)) { IsChecked = true });
        vm.Candidates.Add(new(Supply(PlayerDiscData.ProviderId, "player", true)) { IsChecked = true });
        vm.Candidates.Add(new(Supply(MetadataProviderIds.FreedbJapanese, "freedb", true)) { IsChecked = true });

        var first = vm.Tracks[0];
        first.Artist.SourceOptions.Single(option => option.Source.Name == "MusicBrainz").Pick.Execute(null);
        first.Composer.EditText = "手入力の作曲者";
        first.Composer.ApplyEditCommand.Execute(null);
        var tied = vm.AlbumDetailFields.Single(cell => cell.Key == catalog);
        Assert.True(tied.NeedsChoice);
        Assert.Equal(1, vm.DetailsPendingCount);
        Assert.True(vm.ConfirmMajorityCommand.CanExecute(null));

        vm.ConfirmMajorityCommand.Execute(null);

        Assert.Equal(0, vm.RecommendedCount);
        Assert.False(vm.ConfirmMajorityCommand.CanExecute(null));
        Assert.Equal("多数派の曲名", first.Title.Selected!.Value);
        Assert.Equal("別の歌手", first.Artist.Selected!.Value);
        Assert.Equal("手入力の作曲者", first.Composer.ManualValue);
        Assert.All(vm.Tracks, track => Assert.Equal("Anime", track.Genre.Selected!.Value));
        Assert.Equal("Anime", vm.AlbumDetailFields.Single(cell => cell.Key == genre).Selected!.Value);
        Assert.Equal("多数派のアルバム名", vm.AlbumDetailFields.Single(cell => cell.Key == albumTitle).Selected!.Value);
        Assert.Equal("多数派のアルバムアーティスト", vm.AlbumDetailFields.Single(cell => cell.Key == albumArtist).Selected!.Value);
        Assert.True(tied.NeedsChoice);
        Assert.Null(tied.Selected);
        vm.ToggleLanguageCommand.Execute(null);
        Assert.Equal("多数派の曲名", vm.Tracks[0].Title.Selected!.Value);
        Assert.Equal(1, vm.DetailsPendingCount);

        // Undo restores what the confirmation decided, and nothing that was decided before or after it.
        vm.AlbumDetailFields.Single(cell => cell.Key == albumTitle).SourceOptions.Single(option => option.Source.Name == "MusicBrainz").Pick.Execute(null);
        Assert.True(vm.UndoBulkChoicesCommand.CanExecute(null));
        vm.UndoBulkChoicesCommand.Execute(null);
        Assert.Null(vm.Tracks[0].Title.Selected);
        Assert.True(vm.Tracks[0].Title.ReviewRecommended);
        Assert.Equal("別の歌手", vm.Tracks[0].Artist.Selected!.Value);
        Assert.Equal("手入力の作曲者", vm.Tracks[0].Composer.ManualValue);
        Assert.Equal("別のアルバム名", vm.AlbumDetailFields.Single(cell => cell.Key == albumTitle).Selected!.Value);
        Assert.False(vm.ShowUndoBulkChoices);
        Assert.False(vm.UndoBulkChoicesCommand.CanExecute(null));
        Assert.True(vm.ConfirmMajorityCommand.CanExecute(null));
    }

    [Fact]
    public async Task BulkChangesAreUndoneOneStepAtATimeAndReturnEarlierPicks()
    {
        var vm = await Ready(new Provider());
        if (vm.Language != "ja") vm.ToggleLanguageCommand.Execute(null);
        var release = Candidates()[0];
        var key = new FieldKey(MetadataField.TrackTitle, 1);
        var label = new FieldKey(MetadataField.Label);
        MetadataCandidate Supply(string provider, string value) => release with
        {
            Id = Guid.NewGuid(), Source = new(provider, "disc", null, DateTimeOffset.UtcNow),
            Fields = release.Fields.SetItem(key, value).SetItem(label, value)
        };
        vm.Candidates.Add(new(Supply(MetadataProviderIds.MusicBrainz, "曲A")) { IsChecked = true });
        vm.Candidates.Add(new(Supply(PlayerDiscData.ProviderId, "曲B")) { IsChecked = true });
        Assert.Equal((2, 1), (vm.PendingCount, vm.DetailsPendingCount));
        Assert.Contains("曲 1・アルバム 1", vm.MetadataReviewSummary, StringComparison.Ordinal);
        Assert.False(vm.ShowUndoBulkChoices);

        MetadataSourceOption Option(string name) => vm.Tracks[0].Title.SourceOptions.Single(option => option.Source.Name == name);
        Option("MusicBrainz").Pick.Execute(null);
        Assert.False(vm.ShowUndoBulkChoices);
        Option("Player").ApplyColumn.Execute(null);
        Assert.Equal("曲B", vm.Tracks[0].Title.Selected!.Value);
        vm.FillByListOrderCommand.Execute(null);
        Assert.Equal(0, vm.PendingCount);

        vm.UndoBulkChoicesCommand.Execute(null);
        Assert.Equal(1, vm.DetailsPendingCount);
        Assert.Equal("曲B", vm.Tracks[0].Title.Selected!.Value);
        vm.UndoBulkChoicesCommand.Execute(null);
        Assert.Equal("曲A", vm.Tracks[0].Title.Selected!.Value);
        Assert.False(vm.UndoBulkChoicesCommand.CanExecute(null));
    }

    [Fact]
    public async Task CandidatesOfAnotherCdAreReportedUntilTheyAreUnchecked()
    {
        var vm = await Ready(new Provider());
        var release = Candidates()[0];
        var artist = new FieldKey(MetadataField.AlbumArtist);
        CandidateViewModel Supply(string provider, string name) => new(release with
        {
            Id = Guid.NewGuid(), Source = new(provider, "disc", null, DateTimeOffset.UtcNow), Fields = release.Fields.SetItem(artist, name)
        }) { IsChecked = true };
        vm.Candidates.Add(Supply(MetadataProviderIds.MusicBrainz, "最上静香 (CV.田所あずさ)"));
        vm.Candidates.Add(Supply(MetadataProviderIds.CdInfoMaster, "最上静香 (田所あずさ)"));
        Assert.Empty(vm.DifferentDiscNotice);

        var other = Supply(MetadataProviderIds.FreedbJapanese, "三浦あずさ (CV:たかはし智秋)");
        vm.Candidates.Add(other);
        Assert.Contains("最上静香 (CV.田所あずさ) [MusicBrainz, CD Info Master] / 三浦あずさ (CV:たかはし智秋) [", vm.DifferentDiscNotice, StringComparison.Ordinal);
        other.IsChecked = false;
        Assert.Empty(vm.DifferentDiscNotice);
    }

    [Fact]
    public async Task VoiceCreditSettingsDecideHowArtistsAreComparedAndSaved()
    {
        var vm = await Ready(new Provider());
        var release = Candidates()[0];
        FieldKey album = new(MetadataField.AlbumArtist), first = new(MetadataField.TrackArtist, 1), second = new(MetadataField.TrackArtist, 2);
        CandidateViewModel Supply(string provider, string artist, string unit) => new(release with
        {
            Id = Guid.NewGuid(), Source = new(provider, "disc", null, DateTimeOffset.UtcNow), Release = null,
            Fields = ImmutableDictionary<FieldKey, string>.Empty.Add(album, artist).Add(first, artist).Add(second, unit)
        }) { IsChecked = true };
        void Apply(bool ignore, VoiceCreditSaving saving) =>
            vm.ApplySettings(new() { SuggestMetadata = false, IgnoreVoiceCredit = ignore, VoiceCreditSaving = saving });
        string Artist() => vm.ReviewedTags()[1]["artist"];

        Apply(ignore: false, VoiceCreditSaving.AsSource);
        vm.Candidates.Add(Supply(MetadataProviderIds.CdInfoMaster, "最上静香 (田所あずさ)", "Team (甲)"));
        vm.Candidates.Add(Supply(MetadataProviderIds.MusicBrainz, "最上静香 (CV.田所あずさ)", "Team (甲)"));
        Assert.True(vm.Tracks[0].Artist.NeedsChoice);

        Apply(ignore: true, VoiceCreditSaving.AsSource);
        Assert.False(vm.HasMetadataConflicts);
        Assert.Equal("最上静香 (田所あずさ)", Artist());

        Apply(ignore: true, VoiceCreditSaving.Add);
        Assert.Equal("最上静香 (CV.田所あずさ)", Artist());
        Assert.Equal("最上静香 (CV.田所あずさ)", vm.Tracks[0].Artist.Value);
        Assert.Equal("Team (甲)", vm.ReviewedTags()[2]["artist"]);
        Assert.Equal("最上静香 (田所あずさ)", vm.SubmissionValues()[first]);

        Apply(ignore: false, VoiceCreditSaving.Remove);
        vm.Tracks[0].Artist.Choose(vm.Tracks[0].Artist.SourceChoices[1]);
        Assert.Equal("最上静香 (田所あずさ)", Artist());
        Assert.Equal("最上静香 (田所あずさ)", vm.Tracks[0].Artist.Value);
        vm.Tracks[0].Artist.EditText = "手入力 (CV.田所あずさ)";
        vm.Tracks[0].Artist.ApplyEditCommand.Execute(null);
        Assert.Equal("手入力 (CV.田所あずさ)", Artist());
        Assert.Equal(VoiceCreditSaving.Remove, new CDInfoWorks.Desktop.Settings.DesktopSettings().VoiceCreditSaving);
        Assert.True(new CDInfoWorks.Desktop.Settings.DesktopSettings().IgnoreVoiceCredit);
    }

    [Fact]
    public void SavedSpellingIsAppliedAfterTheSourceCheckAndLeavesTypedValues()
    {
        FieldKey artist = new(MetadataField.TrackArtist, 1), other = new(MetadataField.TrackArtist, 2);
        var candidate = Candidates()[0] with { Fields = ImmutableDictionary<FieldKey, string>.Empty.Add(artist, "A (CV.甲)") };
        var confirmed = ConfirmedMetadata.Confirm(new([candidate], ImmutableDictionary<FieldKey, FieldSelection>.Empty
            .Add(artist, new("A (CV.甲)", ValueOrigin.Provider, candidate.Id)).Add(other, new("B (CV.乙)", ValueOrigin.User, null))),
            true, DateTimeOffset.UtcNow);
        var saved = confirmed.WithSavedSpelling((_, value) => VoiceCredit.Remove(value));
        Assert.Equal("A (甲)", saved.Fields[artist].Value);
        Assert.Equal("B (CV.乙)", saved.Fields[other].Value);
        Assert.Equal(confirmed.ConfirmationId, saved.ConfirmationId);
    }

    [Fact]
    public async Task RipDestinationShowsTheFolderAsFarAsItIsKnown()
    {
        var vm = await Ready(new Provider());
        Assert.Equal(vm.Text("DestinationNotSet"), vm.RipDestination);
        var changes = 0;
        vm.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(vm.RipDestination)) changes++; };
        vm.OutputDirectory = @"D:\Music";
        Assert.True(changes > 0);
        var release = Candidates()[0];
        var title = new FieldKey(MetadataField.AlbumTitle);
        vm.Candidates.Add(new(release with { Fields = release.Fields.SetItem(title, "アルバムA") }) { IsChecked = true });
        Assert.StartsWith(@"D:\Music", vm.RipDestination, StringComparison.Ordinal);
        Assert.Contains("アルバムA", vm.RipDestination, StringComparison.Ordinal);
        vm.Candidates.Add(new(release with
        {
            Id = Guid.NewGuid(), Source = new(PlayerDiscData.ProviderId, "player", null, DateTimeOffset.UtcNow),
            Fields = release.Fields.SetItem(title, "アルバムB")
        }) { IsChecked = true });
        Assert.Equal(Path.Combine(@"D:\Music", "…"), vm.RipDestination);
    }

    [Fact]
    public async Task InATieCreditsPreferMusicBrainzAndGenresPreferMusicCenterWithoutChoosingForTheUser()
    {
        var vm = await Ready(new Provider());
        vm.SuggestMetadata = true;
        var original = Candidates()[0];
        var genre = new FieldKey(MetadataField.TrackGenre, 1);
        var arranger = new FieldKey(MetadataField.Arranger, 1);
        MetadataCandidate Source(string provider, string category, string credit) => original with
        {
            Id = Guid.NewGuid(), Source = new(provider, "disc", null, DateTimeOffset.UtcNow),
            Fields = original.Fields.SetItem(genre, category).SetItem(arranger, credit)
        };
        vm.Candidates.Add(new(Source(MetadataProviderIds.MusicCenter, "Game Music", "Music Center credit")) { IsChecked = true });
        vm.Candidates.Add(new(Source(MetadataProviderIds.MusicBrainz, "Anime", "MusicBrainz credit")) { IsChecked = true });
        var track = vm.Tracks[0];
        Assert.Equal("Game Music", track.Genre.Options[0].Value);
        Assert.Equal("MusicBrainz credit", track.Arranger.Options[0].Value);
        Assert.Null(track.Genre.Selected);
        Assert.Null(track.Arranger.Selected);
        track.Genre.SourceOptions.Single(option => option.Source.Name == "MusicBrainz").Pick.Execute(null);
        vm.ToggleLanguageCommand.Execute(null);
        Assert.Equal("Anime", vm.Tracks[0].Genre.Selected!.Value);
    }

    [Fact]
    public async Task EquivalentGenresShareOneReviewItemAcrossAllTracksAndCanBeAppliedTogether()
    {
        var vm = await Ready(new Provider());
        var original = Candidates()[0];
        var albumGenre = new FieldKey(MetadataField.Genre);
        var rock = original with { Fields = original.Fields.SetItem(albumGenre, "Rock") };
        var player = original with
        {
            Source = new(PlayerDiscData.ProviderId, "test", null, DateTimeOffset.UtcNow),
            Id = Guid.NewGuid(), Fields = original.Fields.SetItem(albumGenre, "Ａｎｉｍａｔｉｏｎ")
        };
        vm.Candidates.Add(new(rock) { IsChecked = true });
        vm.Candidates.Add(new(player) { IsChecked = true });
        Assert.Equal(1, vm.PendingCount);
        Assert.All(vm.Tracks, track => Assert.True(track.Genre.NeedsChoice));
        // The messages count decisions the same way as the review summary: one genre for the whole disc.
        var pending = vm.PendingCount;
        vm.FillByListOrderCommand.Execute(null);
        Assert.Equal(vm.FormatText("FilledByListOrder", pending), vm.Status);
        vm.UndoBulkChoicesCommand.Execute(null);
        Assert.Equal(vm.FormatText("BulkChoicesUndone", pending), vm.Status);
        Assert.Equal(pending, vm.PendingCount);
        vm.Tracks[0].Genre.SourceOptions.Single(option => option.Source.Name == "Player").ApplyColumn.Execute(null);
        Assert.Equal(0, vm.PendingCount);
        Assert.All(vm.Tracks, track => Assert.Equal("Ａｎｉｍａｔｉｏｎ", track.Genre.Selected!.Value));
        Assert.Equal(MetadataComparison.Key(MetadataField.Genre, "Anime"), MetadataComparison.Key(MetadataField.Genre, "Ａｎｉｍａｔｉｏｎ"));
    }

    [Fact]
    public async Task TagPreviewDoesNotShowPlaceholderNamesForUnresolvedTitles()
    {
        var vm = await Ready(new Provider());
        var release = Candidates()[0];
        var key = new FieldKey(MetadataField.TrackTitle, 1);
        var second = release with
        {
            Id = Guid.NewGuid(), Source = new(PlayerDiscData.ProviderId, "player", null, DateTimeOffset.UtcNow),
            Fields = release.Fields.SetItem(key, "別の曲名")
        };
        vm.Candidates.Add(new(release) { IsChecked = true });
        vm.Candidates.Add(new(second) { IsChecked = true });

        Assert.True(vm.HasMetadataConflicts);
        Assert.Equal(vm.ConflictNotice, vm.TagPreviewText);
        Assert.Equal(vm.ConflictNotice, vm.AlbumPathPreview);
        var player = vm.Tracks[0].Title.SourceOptions.Single(option => option.Source.Name == "Player");
        Assert.Contains("Player", player.ApplyColumnLabel, StringComparison.Ordinal);
        player.Pick.Execute(null);
        Assert.False(vm.HasMetadataConflicts);
        Assert.Contains("別の曲名", vm.TagPreviewText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AutomaticModeRequiresChoiceBetweenMultipleCompatibleReleases()
    {
        var editions = Candidates().Select(candidate => candidate with
        {
            Fields = candidate.Fields.SetItem(new(MetadataField.TrackLength, 1), "217133")
                .SetItem(new(MetadataField.TrackLength, 2), "279760").SetItem(new(MetadataField.TrackLength, 3), "232187")
        }).ToArray();
        var provider = new Provider { Search = _ => Task.FromResult<IReadOnlyList<MetadataCandidate>>(editions) };
        var vm = await Ready(provider);
        vm.SuggestMetadata = true;
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Candidates.Count);
        Assert.All(vm.Candidates, row => Assert.False(row.IsChecked));
        var single = editions[0];
        provider.Search = _ => Task.FromResult<IReadOnlyList<MetadataCandidate>>([single]);
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.True(Assert.Single(vm.Candidates).IsChecked);
        var different = single with { Release = single.Release! with { TrackCount = 7 } };
        provider.Search = _ => Task.FromResult<IReadOnlyList<MetadataCandidate>>([different]);
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.True(Assert.Single(vm.Candidates).HasTocMismatch);
        Assert.False(vm.Candidates[0].IsChecked);
    }

    [Fact]
    public async Task ComparisonShowsSameYearAndLeavesDifferentTitlesUnresolvedUntilChosen()
    {
        var vm = await Ready(new Provider { Search = _ => Task.FromResult<IReadOnlyList<MetadataCandidate>>([]) });
        var a = Candidates()[0];
        var titleKey = new FieldKey(MetadataField.TrackTitle, 1);
        var b = a with
        {
            Id = Guid.NewGuid(),
            Source = new(MetadataProviderIds.FreedbJapanese, "rock/fixture", null, DateTimeOffset.UtcNow),
            Fields = a.Fields.SetItem(new(MetadataField.ReleaseDate), "2014").SetItem(titleKey, "別表記")
                .SetItem(new(MetadataField.Genre), "J-Pop")
        };
        vm.Candidates.Add(new(a));
        vm.Candidates.Add(new(b));
        vm.Candidates[0].IsChecked = true;
        vm.Candidates[1].IsChecked = true;
        Assert.True(vm.Candidates[0].IsChecked);
        Assert.True(vm.HasMetadataConflicts);
        Assert.Equal("2014", vm.AlbumFields[2].Value);
        Assert.False(vm.AlbumFields[2].HasConflict);
        Assert.Equal(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja" ? "Jポップ" : "J-Pop", vm.Tracks[0].Genre.Value);
        Assert.Null(vm.Tracks[0].Title.Selected);
        vm.Tracks[0].Title.Selected = vm.Tracks[0].Title.Options.Single(option => option.CandidateId == b.Id);
        Assert.Contains("別表記", vm.ExportNames[0].FileName);
        Assert.False(vm.HasMetadataConflicts);
        vm.Candidates[1].IsChecked = false;
        Assert.False(vm.Tracks[0].Title.HasConflict);
        Assert.DoesNotContain("別表記", vm.ExportNames[0].FileName);
    }

    [Fact]
    public async Task JapaneseGenresGroupAliasesAndKeepOriginalSourceValues()
    {
        var vm = await Ready(new Provider());
        if (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "ja") vm.ToggleLanguageCommand.Execute(null);
        var a = Candidates()[0];
        var albumGenre = new FieldKey(MetadataField.Genre);
        var firstGenre = new FieldKey(MetadataField.TrackGenre, 1);
        var secondGenre = new FieldKey(MetadataField.TrackGenre, 2);
        var musicbrainz = a with
        {
            Fields = a.Fields.SetItem(albumGenre, "Rock; J-Pop").SetItem(firstGenre, "jazz").SetItem(secondGenre, "Unknown Test Genre")
        };
        var freedb = a with
        {
            Id = Guid.NewGuid(),
            Source = new(MetadataProviderIds.FreedbJapanese, "rock/test", null, DateTimeOffset.UtcNow),
            Release = a.Release! with { Disambiguation = "rock" },
            Fields = a.Fields.SetItem(albumGenre, "Ｊポップ、ロック").SetItem(firstGenre, "rock").SetItem(secondGenre, "Unknown Test Genre")
        };
        vm.Candidates.Add(new(musicbrainz) { IsChecked = true });
        vm.Candidates.Add(new(freedb) { IsChecked = true });
        Assert.EndsWith(" | ロック", vm.Candidates[1].Edition);
        Assert.Contains("ロック / ", vm.Candidates[1].Describe(CultureInfo.GetCultureInfo("ja")));
        var album = vm.AdditionalFields.Single(cell => cell.Label.Contains("アルバムジャンル"));
        Assert.False(album.HasConflict);
        Assert.Equal("ロック、Jポップ", album.Value);
        Assert.Equal("Rock; J-Pop", album.Selected!.Value);
        Assert.Equal("Unknown Test Genre", vm.Tracks[1].Genre.Value);
        var choices = vm.Tracks[0].Genre.Options;
        Assert.Contains(choices, choice => choice.Label.Contains("ジャズ") && choice.Value == "jazz");
        Assert.Contains(choices, choice => choice.Label.Contains("ロック") && choice.Value == "rock" && choice.CandidateId == freedb.Id);
        var genre = vm.Tracks[0].Genre;
        var jazz = genre.SourceOptions.Single(option => option.Source.Name == "MusicBrainz");
        Assert.Equal("ジャズ", jazz.Value);
        jazz.Pick.Execute(null);
        Assert.Equal("jazz", genre.Selected!.Value);
        Assert.Equal("ジャズ", genre.EditText);
        Assert.Contains("genre  ジャズ", vm.TagPreviewText);
        Assert.Contains("ロック、Jポップ", vm.AlbumSummary);

        genre.EditText = "Video Game Music";
        genre.ApplyEditCommand.Execute(null);
        Assert.Equal("ゲーム音楽", genre.EditText);
        vm.TrackTemplate = "{track:00} - {genre}";
        Assert.Contains("01 - ゲーム音楽.flac", vm.TagPreviewText);
        Assert.Contains("genre  ゲーム音楽", vm.TagPreviewText);

        vm.ToggleLanguageCommand.Execute(null);
        Assert.Equal("Video Game Music", vm.Tracks[0].Genre.Value);
        Assert.Equal("jazz", vm.Tracks[0].Genre.SourceOptions.Single(option => option.Source.Name == "MusicBrainz").Value);
        Assert.Contains("genre  Video Game Music", vm.TagPreviewText);
        Assert.Contains("01 - Video Game Music.flac", vm.TagPreviewText);
        Assert.EndsWith(" | rock", vm.Candidates[1].Edition);
    }

    [Fact]
    public async Task DetailsBadgeCountsOnlyUnresolvedFieldsInTheFlyout()
    {
        var vm = await Ready(new Provider());
        var a = Candidates()[0];
        var country = new FieldKey(MetadataField.ReleaseCountry);
        var title = new FieldKey(MetadataField.TrackTitle, 1);
        vm.Candidates.Add(new(a with { Fields = a.Fields.SetItem(country, "JP") }) { IsChecked = true });
        vm.Candidates.Add(new(a with { Id = Guid.NewGuid(), Fields = a.Fields.SetItem(country, "US").SetItem(title, "別表記") }) { IsChecked = true });
        Assert.True(vm.HasDetailsPending);
        Assert.Equal(1, vm.DetailsPendingCount);
        var detail = vm.AdditionalFields[0];
        Assert.True(detail.NeedsChoice);
        detail.Selected = detail.Options.Single(option => option.Value == "JP");
        Assert.False(detail.NeedsChoice);
        Assert.False(vm.HasDetailsPending);
        Assert.Equal(0, vm.DetailsPendingCount);
        Assert.True(vm.Tracks[0].Title.NeedsChoice);
        Assert.True(vm.HasMetadataConflicts);
    }

    [Fact]
    public async Task TheSameOutputDirectoryIsReusedForLaterRips()
    {
        var pickerCalls = 0;
        var root = Path.GetTempPath();
        var vm = new MainWindowViewModel(new Drives(), () => new Provider(), DiscIdentifiers.MusicBrainz,
            ripper: new Ripper(), selectFolder: _ => { pickerCalls++; return Task.FromResult<string?>(root); });
        await vm.RefreshDrivesCommand.ExecuteAsync(null);
        Assert.False(vm.StartRipCommand.CanExecute(null));
        vm.ExportFormatIndex = 4;
        Assert.Equal("WAV (.wav)", vm.ExportFormats[vm.ExportFormatIndex]);
        Assert.True(vm.StartRipCommand.CanExecute(null));
        await vm.StartRipCommand.ExecuteAsync(null);
        await vm.StartRipCommand.ExecuteAsync(null);
        Assert.Equal(1, pickerCalls);
        Assert.Equal(root, vm.OutputDirectory);
        Assert.True(vm.OpenSavedFolderCommand.CanExecute(null));
        Assert.All(vm.Tracks, track => Assert.True(track.IsComplete));
    }

    [Fact]
    public async Task ReadingDiscLoadsOffsetAndIniCandidateAndKeepsManualOverride()
    {
        var local = Candidates()[0] with { Source = new(CdPlayerIni.ProviderId, "B3B4D", null, DateTimeOffset.UtcNow) };
        var vm = new MainWindowViewModel(new Drives(), () => new Provider(), DiscIdentifiers.MusicBrainz,
            findOffset: (_, _) => Task.FromResult<int?>(6), readPlayerMetadata: (_, _, _) => Task.FromResult<MetadataCandidate?>(local));
        await vm.RefreshDrivesCommand.ExecuteAsync(null);
        Assert.Equal("+6", vm.ReadOffset);
        Assert.Equal(CdPlayerIni.ProviderId, Assert.Single(vm.Candidates).Candidate.Source.ProviderId);
        Assert.Null(vm.SelectedCandidate);
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.Candidates.Count);
        vm.ReadOffset = "7";
        await vm.ReadDiscCommand.ExecuteAsync(null);
        Assert.Equal("7", vm.ReadOffset);
    }

    [Fact]
    public async Task IniUpdateAddsAndReplacesOnlyItsOwnCandidate()
    {
        MetadataCandidate? local = null;
        var drives = new Drives();
        var vm = new MainWindowViewModel(drives, () => new Provider(), DiscIdentifiers.MusicBrainz,
            readPlayerMetadata: (_, _, _) => Task.FromResult(local));
        await vm.RefreshDrivesCommand.ExecuteAsync(null);
        await vm.SearchCommand.ExecuteAsync(null);
        var chosen = vm.SelectedCandidate = vm.Candidates[1];
        var disc = vm.DiscId;
        local = Candidates()[0] with { Source = new(CdPlayerIni.ProviderId, "B3B4D", null, DateTimeOffset.UtcNow) };
        Assert.True(await vm.ReloadPlayerMetadataAsync());
        var added = vm.Candidates[2];
        Assert.Same(local, added.Candidate);
        Assert.Same(chosen, vm.SelectedCandidate);
        Assert.Equal(disc, vm.DiscId);
        local = local with { Id = Guid.NewGuid() };
        Assert.True(await vm.ReloadPlayerMetadataAsync());
        Assert.Same(added, vm.Candidates[2]);
        local = local with
        {
            Fields = local.Fields.SetItem(new(MetadataField.AlbumTitle), "変更後のタイトル"),
            Release = local.Release! with { Title = "変更後のタイトル" }
        };
        Assert.True(await vm.ReloadPlayerMetadataAsync());
        Assert.Equal(3, vm.Candidates.Count);
        Assert.Equal("変更後のタイトル", vm.Candidates[2].Title);
        Assert.Same(chosen, vm.SelectedCandidate);
        Assert.Null(vm.Confirmed);
    }

    [Fact]
    public async Task ReadImmediatelyShowsBusyAndLogsCompletion()
    {
        var pending = new TaskCompletionSource<DiscToc>();
        var events = new List<string>();
        var drives = new Drives { Read = (_, _) => pending.Task };
        var vm = new MainWindowViewModel(drives, () => new Provider(),
            DiscIdentifiers.MusicBrainz, diagnostic: events.Add);
        vm.SelectedDrive = drives.Available[0];
        var before = vm.Status;
        var reading = vm.ReadDiscCommand.ExecuteAsync(null);
        Assert.True(vm.IsBusy);
        Assert.NotEqual(before, vm.Status);
        Assert.Contains("read.start", events);
        pending.SetResult(MusicBrainzFixtures.Toc());
        await reading;
        Assert.False(vm.IsBusy);
        Assert.Contains("read.completed", events);
        Assert.Equal(MusicBrainzFixtures.DiscId, vm.DiscId);
    }

    [Fact]
    public async Task DriveFailureLogsOnlyCategoryAndNativeCodeAndAllowsRetry()
    {
        var events = new List<string>();
        var drives = new Drives { Read = (_, _) => throw new CdDriveException(CdDriveError.AccessDenied, "private details", 5) };
        var vm = new MainWindowViewModel(drives,
            () => new Provider(), DiscIdentifiers.MusicBrainz, diagnostic: events.Add);
        vm.SelectedDrive = drives.Available[0];
        await vm.ReadDiscCommand.ExecuteAsync(null);
        Assert.Contains("drive.error:AccessDenied:5", events);
        Assert.DoesNotContain(events, s => s.Contains("private"));
        Assert.True(vm.ReadDiscCommand.CanExecute(null));
        Assert.False(vm.IsBusy);
        Assert.Empty(vm.DiscId);
    }

    [Fact]
    public async Task UnwritableDiagnosticLogDoesNotPreventReading()
    {
        var vm = new MainWindowViewModel(new Drives(), () => new Provider(), DiscIdentifiers.MusicBrainz,
            diagnostic: _ => throw new IOException("Cannot write diagnostic log"));
        await vm.RefreshDrivesCommand.ExecuteAsync(null);
        Assert.Equal(MusicBrainzFixtures.DiscId, vm.DiscId);
    }

    [Fact]
    public async Task SelectionIsNeverAutomaticAndNeverConfirmation()
    {
        var vm = await Ready(new Provider());
        Assert.Equal(MusicBrainzFixtures.DiscId, vm.DiscId);
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Candidates.Count);
        Assert.Null(vm.SelectedCandidate);
        Assert.Null(vm.SelectedMetadata);
        Assert.Null(vm.Confirmed);
        vm.SelectedCandidate = vm.Candidates[1];
        Assert.Equal(MusicBrainzFixtures.Release2, vm.SelectedMetadata!.Source.RecordId);
        Assert.Contains(MusicBrainzFixtures.Release2, vm.Details);
        Assert.Equal(3, vm.Tracks.Count());
        Assert.Null(vm.Confirmed);
        Assert.Throws<InvalidOperationException>(() => ConfirmedMetadata.Confirm(new MetadataDraft(
            [vm.SelectedMetadata], vm.SelectedMetadata.Fields.ToImmutableDictionary(p => p.Key,
                p => new FieldSelection(p.Value, ValueOrigin.Provider, vm.SelectedMetadata.Id))), false, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task RefreshAfterSelectionDoesNotCancelItself()
    {
        var vm = await Ready(new Provider());
        await vm.RefreshDrivesCommand.ExecuteAsync(null);
        Assert.Equal(Assert.Single(vm.Drives), vm.SelectedDrive);
        Assert.Equal(MusicBrainzFixtures.DiscId, vm.DiscId);
        Assert.False(vm.IsBusy);
    }

    private static CdDrive Drive(string letter) => new(new(letter), letter, null, null);

    [Theory]
    [InlineData(CdDriveError.NoMedia)]
    [InlineData(CdDriveError.NotReady)]
    public async Task AutomaticReadMovesToNextDriveAndStopsOnSuccess(CdDriveError error)
    {
        var drives = new Drives
        {
            Available = [Drive("D:"), Drive("E:"), Drive("F:")],
            Read = (drive, _) => drive.Value == "D:" ? throw new CdDriveException(error, "Test") : Task.FromResult(MusicBrainzFixtures.Toc())
        };
        var vm = new MainWindowViewModel(drives, () => throw new InvalidOperationException(), DiscIdentifiers.MusicBrainz);

        await vm.RefreshDrivesCommand.ExecuteAsync(null);

        Assert.Equal(new[] { "D:", "E:" }, drives.ReadAttempts.Select(d => d.Value));
        Assert.Equal(drives.Available[1], vm.SelectedDrive);
        Assert.Equal(MusicBrainzFixtures.DiscId, vm.DiscId);
        Assert.True(vm.SearchCommand.CanExecute(null));
        Assert.Empty(vm.Candidates);
    }

    [Theory]
    [InlineData(CdDriveError.NoMedia, "StatusAllDrivesEmpty")]
    [InlineData(CdDriveError.AccessDenied, "StatusDriveScanFailed")]
    public async Task AutomaticReadChecksEachDriveOnceAndReportsOutcome(CdDriveError error, string status)
    {
        var drives = new Drives
        {
            Available = [Drive("D:"), Drive("E:")],
            Read = (drive, _) => throw new CdDriveException(drive.Value == "D:" ? error : CdDriveError.NoMedia, "Test")
        };
        var vm = new MainWindowViewModel(drives, () => new Provider(), DiscIdentifiers.MusicBrainz);

        await vm.RefreshDrivesCommand.ExecuteAsync(null);

        Assert.Equal(drives.Available.Select(d => d.Id), drives.ReadAttempts);
        Assert.Equal(UiStrings.Get(status, CultureInfo.CurrentUICulture), vm.Status);
        Assert.Empty(vm.DiscId);
        Assert.False(vm.SearchCommand.CanExecute(null));
        Assert.True(vm.RefreshDrivesCommand.CanExecute(null));
    }

    [Fact]
    public async Task CancellationPreventsReadingTheNextDrive()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<DiscToc>(TaskCreationOptions.RunContinuationsAsynchronously);
        var drives = new Drives
        {
            Available = [Drive("D:"), Drive("E:")],
            Read = (_, _) => { started.SetResult(); return pending.Task; }
        };
        var vm = new MainWindowViewModel(drives, () => new Provider(), DiscIdentifiers.MusicBrainz);
        var scan = vm.RefreshDrivesCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.CancelCommand.Execute(null);
        pending.SetException(new CdDriveException(CdDriveError.NoMedia, "Test"));
        await scan;
        Assert.Equal(new DriveId("D:"), Assert.Single(drives.ReadAttempts));
        Assert.Equal(UiStrings.Get("StatusCancelled", CultureInfo.CurrentUICulture), vm.Status);
    }

    [Fact]
    public async Task HttpStatusIsShownThenClearedWhenRetrySucceeds()
    {
        var provider = new Provider { Search = _ => throw new MetadataProviderException(MetadataProviderError.Http, 400) };
        var vm = await Ready(provider);
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.Contains("HTTP 400", vm.Status);

        provider.Search = _ => Task.FromResult<IReadOnlyList<MetadataCandidate>>([]);
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.DoesNotContain("HTTP 400", vm.Status);
    }

    [Fact]
    public async Task DriveChangeClearsTocCandidatesAndPreview()
    {
        var vm = await Ready(new Provider());
        await vm.SearchCommand.ExecuteAsync(null);
        vm.SelectedCandidate = vm.Candidates[0];
        vm.SelectedDrive = null;
        Assert.Empty(vm.DiscId);
        Assert.Empty(vm.Candidates);
        Assert.Null(vm.SelectedMetadata);
        Assert.False(vm.SearchCommand.CanExecute(null));
    }

    [Fact]
    public async Task EmptyResultClearsPreviousSelection()
    {
        var provider = new Provider(); var vm = await Ready(provider);
        await vm.SearchCommand.ExecuteAsync(null); vm.SelectedCandidate = vm.Candidates[0];
        provider.Search = _ => Task.FromResult<IReadOnlyList<MetadataCandidate>>([]);
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.Empty(vm.Candidates); Assert.Null(vm.SelectedCandidate); Assert.Null(vm.Confirmed);
    }

    [Theory]
    [InlineData(MetadataProviderError.Network)]
    [InlineData(MetadataProviderError.Timeout)]
    [InlineData(MetadataProviderError.InvalidResponse)]
    [InlineData(MetadataProviderError.RateLimited)]
    public async Task FailureIsLocalizedAndUiCanRetry(MetadataProviderError error)
    {
        var provider = new Provider { Search = _ => throw new MetadataProviderException(error) };
        var vm = await Ready(provider);
        await vm.SearchCommand.ExecuteAsync(null);
        var before = vm.Status;
        vm.ToggleLanguageCommand.Execute(null);
        Assert.NotEqual(before, vm.Status);
        Assert.False(vm.IsBusy);
        Assert.True(vm.SearchCommand.CanExecute(null));
        provider.Search = _ => Task.FromResult(Candidates());
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Candidates.Count);
    }

    [Fact]
    public async Task CancelDiscardsLateResponseEvenIfProviderIgnoresToken()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<MetadataCandidate>>();
        var vm = await Ready(new Provider { Search = _ => pending.Task });
        var task = vm.SearchCommand.ExecuteAsync(null);
        Assert.True(vm.IsBusy);
        Assert.False(vm.ReadDiscCommand.CanExecute(null));
        vm.CancelCommand.Execute(null);
        pending.SetResult(Candidates());
        await task;
        Assert.Empty(vm.Candidates);
        Assert.Null(vm.SelectedMetadata);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task DriveSwitchDiscardsPendingSearch()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<MetadataCandidate>>();
        var vm = await Ready(new Provider { Search = _ => pending.Task });
        var task = vm.SearchCommand.ExecuteAsync(null);
        vm.SelectedDrive = new(new("F:"), "Other drive", null, null);
        pending.SetResult(Candidates()); await task;
        Assert.Empty(vm.DiscId); Assert.Empty(vm.Candidates);
    }
}
