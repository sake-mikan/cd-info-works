using System.Globalization;
using System.Text;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Metadata;

namespace CDInfoWorks.Tests;

public sealed class PlayerDiscDataTests
{
    [Theory]
    [InlineData(0, 0, 0, false, MetadataMatchKind.ExactDiscId)]
    [InlineData(0, 0, 0, true, MetadataMatchKind.ExactDiscId)]
    [InlineData(0, -1, -1, false, MetadataMatchKind.FuzzyToc)]
    [InlineData(1, -1, -1, false, null)]
    [InlineData(0, -1, 0, false, null)]
    [InlineData(0, 0, -1, false, null)]
    [InlineData(0, -2, -2, false, null)]
    [InlineData(0, 1, 1, false, null)]
    public async Task ChecksTrackLengthsAndResolvesGenreIdsFromAReadOnlyRecord(
        int firstTrackDelta, int leadOutDelta, int finalTrackDelta, bool noGenreTable, MetadataMatchKind? expectedMatch)
    {
        var root = Directory.CreateTempSubdirectory("cdinfoworks-player-test-");
        var records = root.CreateSubdirectory("discdata");
        var disc = MusicBrainzFixtures.Toc();
        var file = Path.Combine(records.FullName, "2302d903.cdb");
        var genreMap = PlayerDiscData.GenreFile(root.FullName);
        var codePage = CodePagesEncodingProvider.Instance.GetEncoding(932)!;
        static string Ms(int frames) => (frames * 1_000 / 75).ToString(CultureInfo.InvariantCulture);
        try
        {
            var record = FormattableString.Invariant($"""
                # Disc information file for Player v2.4
                # Please do not modify
                DISCID=2302d903
                DLENGTH={Ms(disc.LeadOutLba + 150 + leadOutDelta)}
                DTITLE=照合用アルバム
                DARTIST=サンプル歌手
                DCOMP=0
                DLABEL=キング
                DNOTES=KICM-1494
                DYEAR=2014
                DGENRE1=264
                DGENRE2=9999
                TRACKS=1,2,3
                TLENGTH1={Ms(disc.Tracks[1].StartLba + firstTrackDelta)}
                TLENGTH2={Ms(disc.Tracks[2].StartLba - disc.Tracks[1].StartLba)}
                TLENGTH3={Ms(disc.LeadOutLba - disc.Tracks[2].StartLba + finalTrackDelta)}
                TTITLE1=第一曲
                TTITLE2=ドラマ - 番外編 その1
                TARTIST1=歌手
                TGENRE11=10
                """);
            var fixtureBytes = codePage.GetBytes(record);
            await File.WriteAllBytesAsync(file, fixtureBytes);
            if (!noGenreTable)
                await File.WriteAllTextAsync(genreMap, "2\r\n264\t1\tGame\r\n10\t1\tJazz\r\n");
            var candidate = await PlayerDiscData.FindAsync(root.FullName, disc, default);
            if (expectedMatch is null) { Assert.Null(candidate); return; }
            Assert.NotNull(candidate);
            Assert.Equal(expectedMatch.Value, candidate.MatchKind);
            Assert.Equal(PlayerDiscData.ProviderId, candidate.Source.ProviderId);
            Assert.Equal("2014", candidate.Fields[new(MetadataField.ReleaseYear)]);
            Assert.Equal("照合用アルバム", candidate.Fields[new(MetadataField.AlbumTitle)]);
            Assert.Equal("第一曲", candidate.Fields[new(MetadataField.TrackTitle, 1)]);
            Assert.Equal("歌手", candidate.Fields[new(MetadataField.TrackArtist, 1)]);
            Assert.Equal("ドラマ - 番外編 その1", candidate.Fields[new(MetadataField.TrackTitle, 2)]);
            Assert.Equal("サンプル歌手", candidate.Fields[new(MetadataField.TrackArtist, 2)]);
            Assert.Equal("キング", candidate.Fields[new(MetadataField.Label)]);
            Assert.Equal("KICM-1494", candidate.Fields[new(MetadataField.CatalogNumber)]);
            Assert.Equal("KICM-1494", Assert.Single(candidate.Release!.Labels).CatalogNumber);
            Assert.Equal(noGenreTable ? null : "Game", candidate.Fields.GetValueOrDefault(new(MetadataField.Genre)));
            Assert.Equal(noGenreTable ? null : "Jazz", candidate.Fields.GetValueOrDefault(new(MetadataField.TrackGenre, 1)));
            Assert.Equal(fixtureBytes, await File.ReadAllBytesAsync(file));
        }
        finally
        {
            File.Delete(file);
            File.Delete(genreMap);
            records.Delete();
            root.Delete();
        }
    }
}
