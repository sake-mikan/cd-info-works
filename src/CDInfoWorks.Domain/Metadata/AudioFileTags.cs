namespace CDInfoWorks.Domain.Metadata;

public enum AudioTagField
{
    Title, Artist, Album, AlbumArtist, Date, Track, TrackTotal, Disc, DiscTotal, Genre,
    Composer, Comment, Lyrics, Grouping, Bpm, Conductor, Isrc, Copyright,
    TitleSort, ArtistSort, AlbumSort, AlbumArtistSort, Lyricist, Arranger, ComposerSort
}

public sealed record AudioTagFieldValue(AudioTagField? Field, string Name, IReadOnlyList<string> Values);
public sealed record AudioTagImage(byte[] Data, string MimeType);
public sealed record AudioTagChange(IReadOnlyList<AudioTagFieldValue> Fields, bool ReplaceCover = false, AudioTagImage? Cover = null);
public sealed record AudioTagVersion(long Length, DateTime ModifiedUtc, DateTime CreatedUtc);
public sealed record AudioTagFileReference(string Path, AudioTagVersion Version);
public sealed record AudioFileTags(string Path, AudioTagVersion Version, IReadOnlyList<AudioTagFieldValue> Fields, AudioTagImage? Cover)
{
    public TimeSpan? Duration { get; init; }
}
