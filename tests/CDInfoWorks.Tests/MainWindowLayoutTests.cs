using CDInfoWorks.Desktop.Settings;
using CDInfoWorks.Desktop.ViewModels;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Tests;

public sealed class MainWindowLayoutTests
{
    [Fact]
    public void FullValuesListEverySpellingAndMarkTheOneInUse()
    {
        MetadataChoice Choice(string provider, string value) => new(value, value, Guid.NewGuid())
        { Provider = provider, Record = provider, Display = value, Sources = [SourceBadge.For(provider)] };
        MetadataChoice[] sources = [Choice("musicbrainz", "A, B"), Choice("player-discdata", "A / B"),
            Choice("freedb-japanese", "C"), Choice("cdinfo-master", "")];
        var cell = new MetadataCellViewModel(new FieldKey(MetadataField.TrackArtist, 1), "label", "—", "choose", [sources[0], sources[2]], sources,
            null, null, null, "apply", "undo", name => name, "manual", "suggested", _ => { }, value => value.Replace(" / ", ", "),
            japaneseGenres: false, consensus: false, emptyExplanation: "");

        Assert.Equal(["A, B", "A / B", "C"], cell.FullValues().Select(value => value.Value));
        Assert.DoesNotContain(cell.FullValues(), value => value.IsAdopted);

        cell.Choose(sources[0]);
        Assert.Equal([true, true, false], cell.FullValues().Select(value => value.IsAdopted));

        cell.EditText = "手入力";
        cell.ApplyEditCommand.Execute(null);
        Assert.Equal("手入力", cell.FullValues()[0].Value);
        Assert.Equal([true, false, false, false], cell.FullValues().Select(value => value.IsAdopted));
    }

    [Theory]
    [InlineData(0, true)]  // FLAC
    [InlineData(1, true)]  // ALAC
    [InlineData(4, false)] // WAV
    [InlineData(6, false)] // CUE + WAV
    [InlineData(7, true)]  // CUE + FLAC
    [InlineData(8, false)] // WMA Lossless uses Windows
    public void FfmpegNoticeIsShownOnlyForFormatsThatNeedIt(int format, bool shown)
    {
        var model = new MainWindowViewModel { FfmpegPath = "" };
        model.ShowEncoderSetupStatus("FfmpegNotSetUp");
        model.ExportFormatIndex = format;
        Assert.Equal(shown, model.EncoderSetupText.Length > 0);
        if (format < 2) Assert.Contains(format == 0 ? "FLAC" : "ALAC", model.EncoderSetupText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(500, 520, 140)] // a long track list keeps its space
    [InlineData(414, 234, 180)]
    [InlineData(834, 234, 260)]
    [InlineData(330, 234, 99)] // nine tracks in the default window
    [InlineData(180, 234, 60)] // a short window
    [InlineData(100, 234, 60)]
    public void FullTextPaneUsesOnlyTheSpaceTheTrackListLeaves(double available, double rows, double height) =>
        Assert.Equal(height, Desktop.Views.MainWindow.DetailsHeightFor(available, rows));

    [Fact]
    public void DriveShortNameLeavesOutTheVendor()
    {
        Assert.Equal("E: DVDRAM GP68N", new CdDrive(new("E:"), "E: HL-DT-ST DVDRAM GP68N", "HL-DT-ST", "DVDRAM GP68N").ShortName);
        Assert.Equal("E:", new CdDrive(new("E:"), "E:", null, null).ShortName);
    }

    [Fact]
    public void WindowLayoutSurvivesSavingSettingsAndIsClearedByReset()
    {
        var directory = Directory.CreateTempSubdirectory("cdinfoworks-layout-");
        try
        {
            var store = new DesktopSettingsStore(Path.Combine(directory.FullName, "settings.json"));
            store.Save(new DesktopSettings
            {
                OutputDirectory = directory.FullName,
                Layout = new() { CandidateShare = 0.3, CoverWidth = 260, DetailsOpen = false, TrackWidths = new Dictionary<int, double> { [3] = 140 } }
            });
            var model = new MainWindowViewModel();
            model.ApplySettings(store.Load());
            Assert.False(model.TrackDetailsOpen);
            var settings = new SettingsViewModel(model, store);
            Assert.True(settings.TrySave());
            var saved = store.Load().Layout!;
            Assert.Equal((0.3, 260d, false, 140d), (saved.CandidateShare, saved.CoverWidth, saved.DetailsOpen, saved.TrackWidths![3]));
            Assert.True(settings.TryReset());
            Assert.Null(store.Load().Layout);
            Assert.True(model.TrackDetailsOpen);
        }
        finally { directory.Delete(recursive: true); }
    }
}
