using System.Text.Json;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Ripping;

namespace CDInfoWorks.Tests;

public sealed class AlbumDiscMapTests
{
    [Fact]
    public async Task ReadsLegacyWavLookupAndRejectsUnrelatedAudioPaths()
    {
        var folder = Directory.CreateTempSubdirectory("cdinfo-map-");
        try
        {
            var toc = new DiscToc([new(1, 0, TrackKind.Audio, false), new(2, 175, TrackKind.Audio, false)], 420);
            var id = DiscIdentifiers.MusicBrainz(toc);
            var file = Path.Combine(folder.FullName, "rip.json");
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(new
            {
                Method = "two agreeing reads per block", MusicBrainzDiscId = id, toc.LeadOutLba,
                Tracks = new[] { new { TrackNumber = 1, Samples = 175L * 588, File = "Track01.wav" },
                    new { TrackNumber = 2, Samples = 245L * 588, File = "Track02.wav" } }
            }));
            var legacy = await AlbumDiscMap.ReadFolderAsync(folder.FullName);
            Assert.NotNull(legacy);
            Assert.Equal(id, DiscIdentifiers.MusicBrainz(legacy.Toc));
            Assert.Equal("Track02.wav", legacy.Files[2]);

            var map = Path.Combine(folder.FullName, AlbumDiscMap.FileName);
            async Task Write(string second) => await File.WriteAllTextAsync(map, JsonSerializer.Serialize(new
            {
                Version = 1, DiscId = id, toc.LeadOutLba, Toc = toc.Tracks,
                Files = new Dictionary<int, string> { [1] = "Z.flac", [2] = second }
            }));
            await Write("A.flac");
            Assert.Equal("Z.flac", (await AlbumDiscMap.ReadFolderAsync(folder.FullName))!.Files[1]);
            await Write("../wrong.flac");
            await Assert.ThrowsAsync<InvalidDataException>(() => AlbumDiscMap.ReadFolderAsync(folder.FullName));
        }
        finally
        {
            foreach (var file in folder.EnumerateFiles()) file.Delete();
            folder.Delete();
        }
    }
}
