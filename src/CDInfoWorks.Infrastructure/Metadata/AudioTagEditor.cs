using System.Globalization;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Ripping;
using TagLib;
using TagLib.Id3v2;
using TagLib.Mpeg4;
using TagLib.Ogg;
using MediaFile = TagLib.File;
using Tag = TagLib.Tag;

namespace CDInfoWorks.Infrastructure.Metadata;

public sealed class AudioTagEditor
{
    public static IReadOnlyList<string> Extensions { get; } = Array.AsReadOnly(new[] { ".mp3", ".flac", ".m4a", ".mp4", ".wav", ".wma" });
    public static bool Supports(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static bool IsMultivalued(AudioTagField? field) => field is null or AudioTagField.Artist or AudioTagField.AlbumArtist
        or AudioTagField.Genre or AudioTagField.Composer or AudioTagField.ArtistSort or AudioTagField.AlbumArtistSort
        or AudioTagField.Lyricist or AudioTagField.Arranger or AudioTagField.ComposerSort;

    public static string CreditStorage(AudioTagField field) => field switch
    {
        AudioTagField.Lyricist => "MP3 / WAV: ID3 TEXT · FLAC: LYRICIST · M4A: ----:com.apple.iTunes:LYRICIST",
        AudioTagField.Arranger => "MP3 / WAV: TXXX:ARRANGER · FLAC: ARRANGER · M4A: ----:com.apple.iTunes:ARRANGER",
        _ => ""
    };

    public static bool IsValidCustomName(string name) => name.Length is > 0 and <= 128 &&
        name == name.Trim() && name.All(c => c is >= ' ' and <= '~' && c != '=') && !ReservedNames.Contains(name);

    public static IEnumerable<AudioTagFieldValue> ProjectFields(AudioFileTags? file, IReadOnlyDictionary<string, string> tags)
    {
        foreach (var (name, value) in tags)
        {
            var field = name switch
            {
                "title" => AudioTagField.Title, "album" => AudioTagField.Album, "artist" => AudioTagField.Artist,
                "album_artist" => AudioTagField.AlbumArtist, "genre" => AudioTagField.Genre, "date" => AudioTagField.Date,
                "composer" => AudioTagField.Composer, "lyricist" => AudioTagField.Lyricist, "arranger" => AudioTagField.Arranger,
                "ISRC" => AudioTagField.Isrc, "track" => AudioTagField.Track, "disc" => AudioTagField.Disc,
                "titlesort" => AudioTagField.TitleSort, "artistsort" => AudioTagField.ArtistSort,
                "albumsort" => AudioTagField.AlbumSort, "albumartistsort" => AudioTagField.AlbumArtistSort,
                "composersort" => AudioTagField.ComposerSort, _ => (AudioTagField?)null
            };
            if (field is AudioTagField.Track or AudioTagField.Disc)
            {
                var parts = value.Split('/', 2);
                yield return new(field, field.ToString()!, [parts[0]]);
                if (parts.Length == 2)
                {
                    var total = field == AudioTagField.Track ? AudioTagField.TrackTotal : AudioTagField.DiscTotal;
                    yield return new(total, total.ToString(), [parts[1]]);
                }
            }
            else if (field is not null)
            {
                // One value, like the names it reads: splitting at ", " would break names that contain commas.
                yield return new(field, field.ToString()!, [value]);
            }
            else
            {
                var existing = file?.Fields.FirstOrDefault(item => item.Field is null && item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                var tagName = existing?.Name ?? name.ToUpperInvariant();
                if (IsValidCustomName(tagName)) yield return new(null, tagName, [value]);
            }
        }
    }

    public AudioFileTags Read(string path) => Read(path, includeDuration: false);

    public AudioFileTags Read(string path, bool includeDuration)
    {
        path = Path.GetFullPath(path);
        var version = Stamp(path);
        using var file = Open(path, includeDuration);
        var native = NativeTag(file);
        var core = native ?? file.Tag;
        var fields = Enum.GetValues<AudioTagField>().Select(field => new AudioTagFieldValue(field, field.ToString(), ReadField(core, field)))
            .Concat(ReadCustom(native)).ToArray();
        var cover = FrontImage(PictureTag(file, core));
        var image = cover is not null && cover.Data.Count <= FrontCover.MaximumBytes
            ? new AudioTagImage(cover.Data.Data, cover.MimeType) : null;
        EnsureCurrent(path, version);
        return new(path, version, fields, image) { Duration = file.Properties?.Duration };
    }

    public AudioFileTags Save(AudioFileTags original, AudioTagChange change, bool keepBackup = false)
    {
        Validate(change);
        var path = original.Path;
        EnsureCurrent(path, original.Version);
        var info = new FileInfo(path);
        if (info.Extension.Equals(".wma", StringComparison.OrdinalIgnoreCase) &&
            change.Fields.FirstOrDefault(field => field.Field is null && IsReservedAsfName(field.Name)) is { } reserved)
            throw new AudioTagValueException(reserved.Name, reserved.Values);
        const FileAttributes denied = FileAttributes.ReadOnly | FileAttributes.ReparsePoint;
        if ((info.Attributes & denied) != 0) throw new IOException("File is read-only or is a link.");
        var staging = Path.Combine(info.DirectoryName!, $".cdinfoworks-tag-{Guid.NewGuid():N}{info.Extension}");
        try
        {
            System.IO.File.Copy(path, staging);
            using (var file = Open(staging))
            {
                var primary = NativeTag(file);
                var tag = primary ?? file.GetTag(FormatTag(file), true) ?? throw new InvalidDataException("Unsupported tag container.");
                if (primary is null) file.Tag.CopyTo(tag, false);
                var riffInfo = file is TagLib.Riff.File && (file.TagTypesOnDisk & TagTypes.RiffInfo) != 0
                    ? file.GetTag(TagTypes.RiffInfo, false) : null;
                foreach (var field in change.Fields)
                {
                    if (field.Field is AudioTagField key)
                    {
                        WriteField(tag, key, field.Values);
                        if (riffInfo is not null && IsRiffMirroredField(key)) WriteField(riffInfo, key, field.Values);
                    }
                    else WriteCustom(tag, field.Name, field.Values);
                }
                if (change.ReplaceCover) WriteCover(PictureTag(file, tag), change.Cover);
                file.Save();
            }
            if (info.Extension.Equals(".wav", StringComparison.OrdinalIgnoreCase))
                using (var wave = System.IO.File.Open(staging, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) CdWave.IncludeTrailingTags(wave);
            var result = Read(staging);
            EnsureSaved(result, change);
            EnsureCurrent(path, original.Version);
            var backup = keepBackup ? path + $".original-{Guid.NewGuid():N}.bak" : null;
            System.IO.File.Replace(staging, path, backup);
            return result with { Path = path, Version = Stamp(path) };
        }
        finally
        {
            try { System.IO.File.Delete(staging); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Saves the change, leaving out each field the container rejects or does not read back as written.
    /// The file keeps its previous value for a field left out; each one is added to <paramref name="skipped"/>.
    /// </summary>
    public AudioFileTags SaveSkippingRejected(AudioFileTags original, AudioTagChange change, ICollection<AudioTagValueException> skipped)
    {
        var fields = change.Fields.ToList();
        while (true)
        {
            try { return Save(original, change with { Fields = fields.ToArray() }); }
            catch (AudioTagValueException ex)
            {
                var index = fields.FindIndex(field => field.Name.Equals(ex.Field, StringComparison.OrdinalIgnoreCase));
                if (index < 0) throw;
                fields.RemoveAt(index);
                skipped.Add(ex);
            }
        }
    }

    private static MediaFile Open(string path, bool includeDuration = false)
    {
        if (!Supports(path)) throw new InvalidDataException("Unsupported audio format.");
        var mp4 = Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase);
        var file = MediaFile.Create(path, mp4 || includeDuration ? ReadStyle.Average : ReadStyle.None);
        if (file.Writeable && !file.PossiblyCorrupt &&
            (!mp4 || file.Properties is { } properties && (properties.MediaTypes & (MediaTypes.Audio | MediaTypes.Video)) == MediaTypes.Audio))
            return file;
        file.Dispose();
        throw new InvalidDataException("Audio container is corrupt or cannot be edited.");
    }

    private static AudioTagVersion Stamp(string path)
    {
        var info = new FileInfo(path);
        return new(info.Length, info.LastWriteTimeUtc, info.CreationTimeUtc);
    }

    private static void EnsureCurrent(string path, AudioTagVersion version)
    {
        if (Stamp(path) != version) throw new AudioTagFileChangedException();
    }

    private static TagTypes FormatTag(MediaFile file) => file switch
    {
        TagLib.Flac.File => TagTypes.Xiph,
        TagLib.Mpeg4.File => TagTypes.Apple,
        TagLib.Asf.File => TagTypes.Asf,
        TagLib.Mpeg.AudioFile or TagLib.Riff.File => TagTypes.Id3v2,
        _ => throw new InvalidDataException("Unsupported audio container.")
    };

    private static Tag? NativeTag(MediaFile file)
    {
        var format = FormatTag(file);
        return (file.TagTypesOnDisk & format) != 0 ? file.GetTag(format, false) : null;
    }

    private static Tag PictureTag(MediaFile file, Tag tag) =>
        file is TagLib.Flac.File ? file.GetTag(TagTypes.FlacMetadata, false) : tag;

    private static bool IsRiffMirroredField(AudioTagField field) => field is AudioTagField.Title or AudioTagField.Artist or
        AudioTagField.Album or AudioTagField.AlbumArtist or AudioTagField.Date or AudioTagField.Track or AudioTagField.TrackTotal or
        AudioTagField.Genre or AudioTagField.Composer or AudioTagField.Comment or AudioTagField.Conductor or AudioTagField.Copyright;

    private static void Validate(AudioTagChange change)
    {
        foreach (var field in change.Fields)
        {
            if (field.Field is null && !IsValidCustomName(field.Name) || !IsMultivalued(field.Field) && field.Values.Count > 1 ||
                field.Values.Count > 64 || field.Values.Any(value => value.Length is 0 or > 65536 || value.Contains('\0')))
                throw new AudioTagValueException(field.Name, field.Values);
            if (field.Field is AudioTagField.Track or AudioTagField.TrackTotal or AudioTagField.Disc or AudioTagField.DiscTotal or AudioTagField.Bpm &&
                field.Values.Count > 0 && (!ushort.TryParse(field.Values[0], NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n == 0))
                throw new AudioTagValueException(field.Name, field.Values);
            if (field.Field == AudioTagField.Date && field.Values.Count > 0 && !ValidDate(field.Values[0]))
                throw new AudioTagValueException(field.Name, field.Values);
        }
        if (change is { ReplaceCover: true, Cover: { } cover })
            FrontCover.FromBytes(cover.Data);
    }

    private static bool ValidDate(string value) =>
        value.Length is 4 or 7 or 10 && DateOnly.TryParseExact(value.Length switch
        { 4 => value + "-01-01", 7 => value + "-01", _ => value }, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static string[] Values(string? value) => string.IsNullOrEmpty(value) ? [] : [value];
    private static string[] Number(uint value) => value == 0 ? [] : [value.ToString(CultureInfo.InvariantCulture)];

    // TagLib's Apple getters split text atoms at ';' and keep only the first part for single-valued fields,
    // so "A; B" would read back as "A". Read those atoms whole.
    private static readonly Dictionary<AudioTagField, ByteVector> AppleWholeTextFields = new()
    {
        [AudioTagField.Title] = ByteVector.FromString("©nam", StringType.Latin1),
        [AudioTagField.Album] = ByteVector.FromString("©alb", StringType.Latin1),
        [AudioTagField.Comment] = ByteVector.FromString("©cmt", StringType.Latin1),
        [AudioTagField.TitleSort] = ByteVector.FromString("sonm", StringType.Latin1),
        [AudioTagField.AlbumSort] = ByteVector.FromString("soal", StringType.Latin1),
    };

    private static string? AppleText(AppleTag apple, ByteVector type) =>
        apple.DataBoxes(type).Select(box => box.Text).FirstOrDefault(text => text is not null);

    // M4A stores these as one text atom joined with "; " and TagLib splits it again at each ';' when reading.
    private static bool IsAppleJoinedField(AudioTagField? field) => field is AudioTagField.Artist or AudioTagField.AlbumArtist or
        AudioTagField.Genre or AudioTagField.Composer or AudioTagField.ArtistSort or AudioTagField.AlbumArtistSort or AudioTagField.ComposerSort;

    private static IEnumerable<string> AppleJoinedValues(IEnumerable<string> values) =>
        values.SelectMany(value => value.Split(';')).Select(value => value.Trim());

    private static string[] ReadField(Tag tag, AudioTagField field) =>
        tag is AppleTag apple && AppleWholeTextFields.TryGetValue(field, out var atom) ? Values(AppleText(apple, atom)) : field switch
    {
        AudioTagField.Title => Values(tag.Title),
        AudioTagField.Artist => tag.Performers,
        AudioTagField.Album => Values(tag.Album),
        AudioTagField.AlbumArtist => tag.AlbumArtists,
        AudioTagField.Date => Values(ReadDate(tag)),
        AudioTagField.Track => Number(tag.Track),
        AudioTagField.TrackTotal => Number(tag.TrackCount),
        AudioTagField.Disc => Number(tag.Disc),
        AudioTagField.DiscTotal => Number(tag.DiscCount),
        AudioTagField.Genre => tag.Genres,
        AudioTagField.Composer => tag.Composers,
        AudioTagField.Lyricist => ReadCredit(tag, "LYRICIST"),
        AudioTagField.Arranger => ReadCredit(tag, "ARRANGER"),
        AudioTagField.Comment => Values(tag.Comment),
        AudioTagField.Lyrics => Values(tag.Lyrics),
        AudioTagField.Grouping => Values(tag.Grouping),
        AudioTagField.Bpm => Number(tag.BeatsPerMinute),
        AudioTagField.Conductor => Values(tag.Conductor),
        AudioTagField.Isrc => Values(tag is TagLib.Asf.Tag asf ? asf.GetDescriptorString("WM/ISRC", "ISRC") : tag.ISRC),
        AudioTagField.Copyright => Values(tag.Copyright),
        AudioTagField.TitleSort => Values(tag.TitleSort),
        AudioTagField.ArtistSort => tag.PerformersSort,
        AudioTagField.AlbumSort => Values(tag.AlbumSort),
        AudioTagField.AlbumArtistSort => tag.AlbumArtistsSort,
        AudioTagField.ComposerSort => tag is TagLib.Asf.Tag sort ? sort.GetDescriptorStrings("WM/ComposerSortOrder") : tag.ComposersSort,
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    private static void WriteField(Tag tag, AudioTagField field, IReadOnlyList<string> values)
    {
        var list = values.ToArray();
        var value = list.FirstOrDefault();
        uint N() => value is null ? 0 : uint.Parse(value, CultureInfo.InvariantCulture);
        if (tag is TagLib.Id3v2.Tag id3 && list.Length > 1) id3.Version = 4;
        switch (field)
        {
            case AudioTagField.Title: tag.Title = value; break;
            case AudioTagField.Artist: tag.Performers = list; break;
            case AudioTagField.Album: tag.Album = value; break;
            case AudioTagField.AlbumArtist: tag.AlbumArtists = list; break;
            case AudioTagField.Date: WriteDate(tag, value); break;
            case AudioTagField.Track: tag.Track = N(); break;
            case AudioTagField.TrackTotal: tag.TrackCount = N(); break;
            case AudioTagField.Disc: tag.Disc = N(); break;
            case AudioTagField.DiscTotal: tag.DiscCount = N(); break;
            case AudioTagField.Genre: tag.Genres = list; break;
            case AudioTagField.Composer: tag.Composers = list; break;
            case AudioTagField.Lyricist:
                if (tag is TagLib.Id3v2.Tag lyrics)
                {
                    lyrics.RemoveFrames("TEXT");
                    WriteCustom(lyrics, "LYRICIST", []);
                    if (list.Length != 0) TextInformationFrame.Get(lyrics, "TEXT", StringType.UTF16, true).Text = list;
                }
                else WriteCustom(tag, "LYRICIST", list);
                break;
            case AudioTagField.Arranger: WriteCustom(tag, "ARRANGER", list); break;
            case AudioTagField.Comment: tag.Comment = value; break;
            case AudioTagField.Lyrics: tag.Lyrics = value; break;
            case AudioTagField.Grouping: tag.Grouping = value; break;
            case AudioTagField.Bpm: tag.BeatsPerMinute = N(); break;
            case AudioTagField.Conductor: tag.Conductor = value; break;
            case AudioTagField.Isrc:
                if (tag is TagLib.Asf.Tag asf) asf.SetDescriptorString(value, "WM/ISRC", "ISRC");
                else tag.ISRC = value;
                break;
            case AudioTagField.Copyright: tag.Copyright = value; break;
            case AudioTagField.TitleSort: tag.TitleSort = value; break;
            case AudioTagField.ArtistSort: tag.PerformersSort = list; break;
            case AudioTagField.AlbumSort: tag.AlbumSort = value; break;
            case AudioTagField.AlbumArtistSort: tag.AlbumArtistsSort = list; break;
            case AudioTagField.ComposerSort:
                if (tag is TagLib.Asf.Tag sort) sort.SetDescriptorStrings(list, "WM/ComposerSortOrder");
                else tag.ComposersSort = list;
                break;
            default: throw new ArgumentOutOfRangeException(nameof(field));
        }
    }

    private static readonly ByteVector AppleDate = ByteVector.FromString("©day", StringType.Latin1);
    private static string? ReadDate(Tag tag) => (tag switch
    {
        TagLib.Id3v2.Tag id3 => TextInformationFrame.Get(id3, "TDRC", false)?.Text.FirstOrDefault(),
        XiphComment xiph => xiph.GetFirstField("DATE"),
        AppleTag apple => AppleText(apple, AppleDate),
        TagLib.Asf.Tag asf => asf.GetDescriptorString("WM/Year", "date"),
        _ => null
    }) ?? Number(tag.Year).FirstOrDefault();

    private static void WriteDate(Tag tag, string? value)
    {
        switch (tag)
        {
            case XiphComment xiph:
                xiph.SetField("DATE", Values(value));
                break;
            case AppleTag apple:
                if (value is null) apple.ClearData(AppleDate);
                else apple.SetText(AppleDate, value);
                break;
            case TagLib.Id3v2.Tag id3:
                id3.Year = 0;
                if (value is not null)
                {
                    if (value.Length > 4) id3.Version = 4;
                    TextInformationFrame.Get(id3, "TDRC", true).Text = [value];
                }
                break;
            case TagLib.Riff.InfoTag riff:
                riff.SetValue("ICRD", Values(value));
                break;
            case TagLib.Asf.Tag asf:
                asf.SetDescriptorString(value, "WM/Year", "date");
                break;
        }
    }

    private const string AppleFreeformNamespace = "com.apple.iTunes";
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "TITLE", "ARTIST", "ALBUM", "ALBUMARTIST", "ALBUM ARTIST", "ALBUM_ARTIST", "DATE", "YEAR", "TRACK", "TRACKNUMBER",
        "TOTALTRACKS", "TRACKTOTAL", "TRACKCOUNT", "DISC", "DISCNUMBER", "DISCTOTAL", "TOTALDISCS", "DISCCOUNT", "GENRE",
        "COMPOSER", "COMMENT", "DESCRIPTION", "LYRICS", "UNSYNCEDLYRICS", "GROUPING", "BPM", "CONDUCTOR", "ISRC",
        "COPYRIGHT", "TITLESORT", "ARTISTSORT", "ALBUMSORT", "ALBUMARTISTSORT", "METADATA_BLOCK_PICTURE", "COVERART", "COVERARTMIME",
        "LYRICIST", "ARRANGER", "COMPOSERSORT"
    };

    private static string[] ReadCredit(Tag tag, string name)
    {
        if (name == "LYRICIST" && tag is TagLib.Id3v2.Tag id3 &&
            TextInformationFrame.Get(id3, "TEXT", false)?.Text is { Length: > 0 } text) return text;
        if (tag is TagLib.Asf.Tag asf) return asf.GetDescriptorStrings(AsfCredit(name), name);
        return RawCustom(tag).Where(field => field.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            .SelectMany(field => field.Values).ToArray();
    }

    private static IEnumerable<(string Name, string[] Values)> RawCustom(Tag? tag) => tag switch
    {
            XiphComment xiph => xiph.Select(name => (name, xiph.GetField(name))),
            TagLib.Id3v2.Tag id3 => id3.GetFrames<UserTextInformationFrame>().Select(frame => (frame.Description, frame.Text)),
            AppleTag apple => AppleCustomFields(apple).Select(field => (field.Name, field.Atom.Children.OfType<AppleDataBox>()
                .Select(data => data.Text).Where(value => value is not null).ToArray())),
            TagLib.Asf.Tag asf => asf.Where(field => field.Type == TagLib.Asf.DataType.Unicode && !IsReservedAsfName(field.Name))
                .Select(field => (field.Name, new[] { field.ToString() })),
            _ => []
    };

    private static IEnumerable<AudioTagFieldValue> ReadCustom(Tag? tag) =>
        RawCustom(tag).Where(field => IsValidCustomName(field.Name)).GroupBy(field => field.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => new AudioTagFieldValue(null, group.Key, group.SelectMany(f => f.Values).ToArray()));

    private static IEnumerable<(Box Atom, string Name)> AppleCustomFields(AppleTag tag)
    {
        foreach (var box in tag)
        {
            if (box.BoxType.ToString() != "----") continue;
            var parts = box.Children.OfType<AppleAdditionalInfoBox>().ToArray();
            if (parts.FirstOrDefault(b => b.BoxType.ToString() == "mean")?.Text == AppleFreeformNamespace &&
                parts.FirstOrDefault(b => b.BoxType.ToString() == "name")?.Text is { } name)
                yield return (box, name);
        }
    }

    private static bool IsReservedAsfName(string name) => name.StartsWith("WM/", StringComparison.OrdinalIgnoreCase);

    private static void WriteCustom(Tag tag, string name, IReadOnlyList<string> values)
    {
        switch (tag)
        {
            case XiphComment xiph:
                xiph.SetField(name, values.ToArray());
                break;
            case TagLib.Id3v2.Tag id3:
                foreach (var frame in id3.GetFrames<UserTextInformationFrame>().Where(f =>
                    string.Equals(f.Description, name, StringComparison.OrdinalIgnoreCase)).ToArray())
                    id3.RemoveFrame(frame);
                if (values.Count == 0) break;
                if (values.Count > 1) id3.Version = 4;
                id3.AddFrame(new UserTextInformationFrame(name, StringType.UTF16) { Text = values.ToArray() });
                break;
            case AppleTag apple:
                WriteAppleCustom(apple, name, values);
                break;
            case TagLib.Asf.Tag asf:
                var descriptorName = AsfCredit(name);
                foreach (var existing in asf.Where(field => field.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                    field.Name.Equals(descriptorName, StringComparison.OrdinalIgnoreCase)).Select(field => field.Name).Distinct().ToArray())
                    asf.RemoveDescriptors(existing);
                if (values.Count > 0)
                    asf.SetDescriptors(descriptorName, values.Select(value => new TagLib.Asf.ContentDescriptor(descriptorName, value)).ToArray());
                break;
        }
    }

    private static string AsfCredit(string name) => name switch
    {
        "LYRICIST" => "WM/Writer",
        "ARRANGER" => "WM/Arranger",
        _ => name
    };

    private static void WriteAppleCustom(AppleTag apple, string name, IReadOnlyList<string> values)
    {
        // Use the on-disk spelling for removal. Multiple text values share the same freeform atom.
        var existing = AppleCustomFields(apple).Where(field => field.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var field in existing)
            apple.SetDashBox(AppleFreeformNamespace, field.Name, "");
        if (values.Count == 0) return;
        name = existing.Length > 0 ? existing[0].Name : name;
        apple.SetDashBox(AppleFreeformNamespace, name, values[0]);
        var atom = AppleCustomFields(apple).Single(field => field.Name == name).Atom;
        foreach (var value in values.Skip(1))
            atom.AddChild(new AppleDataBox(ByteVector.FromString(value, StringType.UTF8), (uint)AppleDataBox.FlagType.ContainsText));
    }

    private static IPicture? FrontImage(Tag tag) => tag.Pictures.FirstOrDefault(image => image.Type == PictureType.FrontCover) ??
        (tag is AppleTag ? tag.Pictures.FirstOrDefault() : null);

    private static void WriteCover(Tag tag, AudioTagImage? image)
    {
        var pictures = tag is AppleTag
            ? image is null ? [] : tag.Pictures.Skip(1).ToList()
            : tag.Pictures.Where(picture => picture.Type != PictureType.FrontCover).ToList();
        if (image is not null)
        {
            var cover = FrontCover.FromBytes(image.Data);
            pictures.Insert(0, new Picture(new ByteVector(image.Data))
            { MimeType = cover.Extension == ".png" ? "image/png" : "image/jpeg", Type = PictureType.FrontCover, Description = "" });
        }
        tag.Pictures = pictures.ToArray();
    }

    private static void EnsureSaved(AudioFileTags result, AudioTagChange change)
    {
        var apple = Path.GetExtension(result.Path) is { } extension &&
            (extension.Equals(".m4a", StringComparison.OrdinalIgnoreCase) || extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase));
        foreach (var wanted in change.Fields)
        {
            var read = result.Fields.FirstOrDefault(field => field.Field == wanted.Field &&
                (field.Field is not null || field.Name.Equals(wanted.Name, StringComparison.OrdinalIgnoreCase)));
            var expected = wanted.Values;
            if (wanted.Field is AudioTagField.Track or AudioTagField.TrackTotal or AudioTagField.Disc or AudioTagField.DiscTotal or AudioTagField.Bpm &&
                expected.Count > 0) expected = Number(uint.Parse(expected[0], CultureInfo.InvariantCulture));
            var stored = read?.Values ?? [];
            if (apple && IsAppleJoinedField(wanted.Field) && AppleJoinedValues(stored).SequenceEqual(AppleJoinedValues(expected))) continue;
            if (!stored.SequenceEqual(expected)) throw new AudioTagValueException(wanted.Name, expected, read?.Values ?? []);
        }
        if (change.ReplaceCover && !(result.Cover?.Data ?? []).AsSpan().SequenceEqual(change.Cover?.Data ?? []))
            throw new InvalidDataException("The cover could not be stored in this file.");
    }
}

public sealed class AudioTagFileChangedException() : IOException("The audio file changed since it was opened.");
public sealed class AudioTagValueException(string field, IReadOnlyList<string>? expected = null, IReadOnlyList<string>? stored = null)
    : IOException($"Invalid or unsupported tag value: {field}.")
{
    public string Field { get; } = field;
    /// <summary>The values that were to be written, when known.</summary>
    public IReadOnlyList<string>? Expected { get; } = expected;
    /// <summary>The values read back after saving, when the save completed but did not match.</summary>
    public IReadOnlyList<string>? Stored { get; } = stored;
}
