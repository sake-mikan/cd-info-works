using CDInfoWorks.Desktop.ViewModels;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Tests;

public sealed class FillByListOrderTests
{
    private static readonly Guid MusicCenter = Guid.NewGuid(), MusicBrainz = Guid.NewGuid(), CdInfoMaster = Guid.NewGuid();

    private static MetadataChoice Choice(Guid id, string provider, string value) =>
        new(value, value, id) { Provider = provider, Record = provider, Sources = [SourceBadge.For(provider)] };

    private static MetadataCellViewModel Cell(MetadataField field, params MetadataChoice[] sourceChoices)
    {
        var options = sourceChoices.Where(choice => choice.Value.Length > 0).DistinctBy(choice => choice.Value).ToArray();
        return new MetadataCellViewModel(new FieldKey(field, 1), "label", "—", "choose", options, sourceChoices,
            options.Length == 1 ? options[0] : null, null, null, "apply", "undo", name => name, "manual", "suggested",
            _ => { }, value => value, japaneseGenres: false, consensus: false, emptyExplanation: "");
    }

    [Fact]
    public void TopSourceWinsAndEmptyFieldsFallThrough()
    {
        Guid[] order = [MusicCenter, MusicBrainz, CdInfoMaster];
        var title = Cell(MetadataField.TrackTitle, Choice(MusicCenter, "music-center", "曲A"), Choice(MusicBrainz, "musicbrainz", "Song A"),
            Choice(CdInfoMaster, "cdinfo-master", "曲A（別表記）"));
        Assert.Equal("曲A", MainWindowViewModel.ListOrderChoice(title, order)?.Value);

        var composer = Cell(MetadataField.Composer, Choice(MusicCenter, "music-center", ""), Choice(MusicBrainz, "musicbrainz", "作曲者X"),
            Choice(CdInfoMaster, "cdinfo-master", "作曲者Y"));
        var picked = MainWindowViewModel.ListOrderChoice(composer, order);
        Assert.Equal("作曲者X", picked?.Value);
        Assert.Equal("musicbrainz", picked?.Provider);
    }

    [Fact]
    public void LeavesDecidedFieldsAlone()
    {
        Guid[] order = [MusicCenter, MusicBrainz];
        var chosen = Cell(MetadataField.TrackTitle, Choice(MusicCenter, "music-center", "曲A"), Choice(MusicBrainz, "musicbrainz", "Song A"));
        chosen.Choose(chosen.SourceChoices[1]);
        Assert.Null(MainWindowViewModel.ListOrderChoice(chosen, order));

        var typed = Cell(MetadataField.TrackTitle, Choice(MusicCenter, "music-center", "曲A"), Choice(MusicBrainz, "musicbrainz", "Song A"));
        typed.EditText = "手入力";
        typed.ApplyEditCommand.Execute(null);
        Assert.Null(MainWindowViewModel.ListOrderChoice(typed, order));

        var nothing = Cell(MetadataField.TrackTitle, Choice(MusicCenter, "music-center", ""), Choice(MusicBrainz, "musicbrainz", ""));
        Assert.Null(MainWindowViewModel.ListOrderChoice(nothing, order));
    }

    [Fact]
    public void UncheckedCandidatesAreNotUsed()
    {
        var cell = Cell(MetadataField.TrackTitle, Choice(MusicCenter, "music-center", "曲A"), Choice(MusicBrainz, "musicbrainz", "Song A"));
        Assert.Equal("Song A", MainWindowViewModel.ListOrderChoice(cell, [MusicBrainz])?.Value);
    }
}
