using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Platform.Windows;

namespace CDInfoWorks.Tests;

public sealed class WindowsRecycleBinTests
{
    [Fact]
    public async Task KeepsOriginalsWhenAnInputChangedOrTheSavedCopyIsMissingOrOverlaps()
    {
        if (!OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("cdinfoworks-recycle-check-");
        var original = Path.Combine(directory.FullName, "original.flac");
        var output = Path.Combine(directory.FullName, "saved.flac");
        try
        {
            await File.WriteAllTextAsync(original, "original");
            await File.WriteAllTextAsync(output, "saved");
            var info = new FileInfo(original);
            var source = new AudioTagFileReference(original, new(info.Length, info.LastWriteTimeUtc, info.CreationTimeUtc));
            Assert.Equal(0, await WindowsRecycleBin.MoveImportedAudioAsync([source], [original], default));
            Assert.Equal(0, await WindowsRecycleBin.MoveImportedAudioAsync([source], [output + ".missing"], default));
            await File.AppendAllTextAsync(original, " changed");
            Assert.Equal(0, await WindowsRecycleBin.MoveImportedAudioAsync([source], [output], default));
            Assert.Equal("original changed", await File.ReadAllTextAsync(original));
            Assert.Equal("saved", await File.ReadAllTextAsync(output));
        }
        finally { directory.Delete(recursive: true); }
    }
}
