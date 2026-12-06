using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Ripping;
using CDInfoWorks.Domain.Ripping;
using System.Security.Cryptography;

namespace CDInfoWorks.Tests;

public sealed class AudioTagEditorTests
{
    [Fact]
    public void SavesAndClearsSelectedTagsAndPreservesOtherFields()
    {
        var path = CreateWave();
        try
        {
            var editor = new AudioTagEditor();
            var tagged = editor.Save(editor.Read(path), new([
                new(AudioTagField.Title, "Title", ["曲名"]),
                new(AudioTagField.Genre, "Genre", ["ロック", "アニメ"]),
                new(AudioTagField.Date, "Date", ["2014-02-05"]),
                new(null, "CATALOGNUMBER", ["KICM-1494"])]));
            Assert.Equal(["曲名"], tagged.Fields.Single(field => field.Field == AudioTagField.Title).Values);
            Assert.Equal(["2014-02-05"], tagged.Fields.Single(field => field.Field == AudioTagField.Date).Values);
            editor.Save(tagged, new([new(AudioTagField.Title, "Title", [])]));
            var edited = editor.Read(path);
            Assert.Empty(edited.Fields.Single(field => field.Field == AudioTagField.Title).Values);
            Assert.Equal(["ロック", "アニメ"], edited.Fields.Single(field => field.Field == AudioTagField.Genre).Values);
            Assert.Equal(["KICM-1494"], edited.Fields.Single(field => field.Name == "CATALOGNUMBER").Values);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void InvalidEditsAndStaleSnapshotsLeaveOriginalUntouched()
    {
        var path = CreateWave();
        try
        {
            var editor = new AudioTagEditor();
            var snapshot = editor.Read(path);
            var original = File.ReadAllBytes(path);
            Assert.Throws<AudioTagValueException>(() => editor.Save(snapshot, new([new(AudioTagField.Date, "Date", ["2023-02-29"])])));
            Assert.Equal(original, File.ReadAllBytes(path));
            var external = editor.Save(snapshot, new([new(AudioTagField.Title, "Title", ["External"])]));
            Assert.Throws<AudioTagFileChangedException>(() => editor.Save(snapshot, new([new(AudioTagField.Title, "Title", ["Stale"])])));
            Assert.Equal(external.Version, editor.Read(path).Version);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SaveSkippingRejectedKeepsAcceptedFieldsAndReportsTheRejectedOne()
    {
        var path = CreateWave();
        try
        {
            var editor = new AudioTagEditor();
            var skipped = new List<AudioTagValueException>();
            var saved = editor.SaveSkippingRejected(editor.Read(path), new([
                new(AudioTagField.Title, "Title", ["曲名"]),
                new(AudioTagField.Date, "Date", ["2026/01/21"]),
                new(AudioTagField.Composer, "Composer", ["家原正樹 / Lauren Kaori"])]), skipped);
            var error = Assert.Single(skipped);
            Assert.Equal("Date", error.Field);
            Assert.Equal(["2026/01/21"], error.Expected);
            Assert.Null(error.Stored);
            Assert.Equal(["曲名"], saved.Fields.Single(field => field.Field == AudioTagField.Title).Values);
            Assert.Equal(["家原正樹 / Lauren Kaori"], editor.Read(path).Fields.Single(field => field.Field == AudioTagField.Composer).Values);
            Assert.Empty(editor.Read(path).Fields.Single(field => field.Field == AudioTagField.Date).Values);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void M4aKeepsSemicolonsInCreditsAndTitles()
    {
        // HOPEFUL FE@THERS -Luna- track 10: the composer credit came joined with "; ", which TagLib splits when reading M4A.
        var path = Path.Combine(Path.GetTempPath(), $"cdinfoworks-tag-test-{Guid.NewGuid():N}.m4a");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "silence-alac.m4a"), path);
        try
        {
            var editor = new AudioTagEditor();
            var skipped = new List<AudioTagValueException>();
            editor.SaveSkippingRejected(editor.Read(path), new(AudioTagEditor.ProjectFields(null, new Dictionary<string, string>
            {
                ["title"] = "Song; Reprise",
                ["album"] = "Album; Deluxe",
                ["composer"] = "Lauren Kaori; 家原正樹",
                ["artistsort"] = "A; B",
                ["date"] = "2026-01-21"
            }).ToArray()), skipped);
            Assert.Empty(skipped);
            var saved = editor.Read(path);
            Assert.Equal(["Song; Reprise"], saved.Fields.Single(field => field.Field == AudioTagField.Title).Values);
            Assert.Equal(["Album; Deluxe"], saved.Fields.Single(field => field.Field == AudioTagField.Album).Values);
            Assert.Equal(["Lauren Kaori", "家原正樹"], saved.Fields.Single(field => field.Field == AudioTagField.Composer).Values);
            Assert.Equal(["2026-01-21"], saved.Fields.Single(field => field.Field == AudioTagField.Date).Values);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void RejectedTagValuesAreLoggedWithInvisibleCharactersEscaped()
    {
        // Built from code points so the invisible character and the escapes stay unambiguous in this source file.
        const char quote = '"', backslash = (char)0x5C, zeroWidthSpace = (char)0x200B;
        var error = new AudioTagValueException("ArtistSort", ["ルナ" + zeroWidthSpace, $"{quote}A{backslash}B{quote}"], ["ルナ"]);
        var expected = $"field=ArtistSort, expected=[{quote}ルナ{backslash}u200B{quote}, " +
            $"{quote}{backslash}{quote}A{backslash}{backslash}B{backslash}{quote}{quote}], stored=[{quote}ルナ{quote}]";
        Assert.Equal(expected, RipQualityLog.TagValueDetail(error));
        Assert.Equal("field=Date, expected=unknown, stored=unknown", RipQualityLog.TagValueDetail(new("Date")));
        Assert.Contains("Date", new AudioTagValueException("Date").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CreditsAndLyricsRemainSeparateAndEditingKeepsWavPcm()
    {
        var path = CreateWave();
        var before = File.ReadAllBytes(path);
        try
        {
            var samples = (before.Length - CdWave.HeaderSize) / CdWave.BytesPerFrame;
            var track = new TrackReadResult(1, path, Convert.ToHexString(SHA256.HashData(before.AsSpan(CdWave.HeaderSize))), samples, []);
            var editor = new AudioTagEditor();
            var tagged = editor.Save(editor.Read(path), new([
                new(AudioTagField.Lyricist, "Lyricist", ["作詞家A", "作詞家B"]),
                new(AudioTagField.Arranger, "Arranger", ["編曲家"]),
                new(AudioTagField.Lyrics, "Lyrics", ["歌詞本文"])]), keepBackup: true);
            Assert.Equal(["作詞家A", "作詞家B"], tagged.Fields.Single(field => field.Field == AudioTagField.Lyricist).Values);
            Assert.Equal(["編曲家"], tagged.Fields.Single(field => field.Field == AudioTagField.Arranger).Values);
            Assert.Equal(["歌詞本文"], tagged.Fields.Single(field => field.Field == AudioTagField.Lyrics).Values);
            using (var pcm = CdWave.OpenChecked(track, samples, default))
                Assert.Equal(before[CdWave.HeaderSize], pcm.ReadByte());
            var backup = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".original-*.bak"));
            Assert.Equal(before, File.ReadAllBytes(backup));
        }
        finally
        {
            File.Delete(path);
            foreach (var copy in Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".original-*.bak")) File.Delete(copy);
        }
    }

    [Fact]
    public async Task CellEditsAreSavedOnlyToTheirFilesAfterSelectionChanges()
    {
        var first = CreateWave();
        var second = CreateWave();
        try
        {
            var editor = new AudioTagEditor();
            var untouched = File.ReadAllBytes(second);
            using var vm = new CDInfoWorks.Desktop.ViewModels.TagEditorViewModel("ja", editor);
            await vm.OpenAsync([first, second]);
            var row = vm.VisibleFiles.Single(file => file.FullPath == first);
            vm.StageCell(row, AudioTagField.Title, "修正した曲名");
            vm.StageCell(row, AudioTagField.Genre, "Anime");
            vm.SetSelection([vm.VisibleFiles.Single(file => file.FullPath == second)]);
            Assert.Equal("修正した曲名", row.TrackTitle);
            Assert.Equal("アニメ", row.Genre);
            Assert.Contains("修正した曲名", vm.PreviewChanges());
            await vm.SaveCommand.ExecuteAsync(null);
            Assert.Equal(["修正した曲名"], editor.Read(first).Fields.Single(field => field.Field == AudioTagField.Title).Values);
            Assert.Equal(untouched, File.ReadAllBytes(second));
            Assert.False(vm.Dirty);
        }
        finally
        {
            File.Delete(first);
            File.Delete(second);
        }
    }

    private static string CreateWave()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cdinfoworks-tag-test-{Guid.NewGuid():N}.wav");
        using var stream = File.Create(path);
        using var output = new BinaryWriter(stream);
        const int payload = 2352;
        output.Write("RIFF"u8);
        output.Write(36 + payload);
        output.Write("WAVEfmt "u8);
        output.Write(16);
        output.Write((short)1);
        output.Write((short)2);
        output.Write(44100);
        output.Write(176400);
        output.Write((short)4);
        output.Write((short)16);
        output.Write("data"u8);
        output.Write(payload);
        output.Write(new byte[payload]);
        return path;
    }
}
