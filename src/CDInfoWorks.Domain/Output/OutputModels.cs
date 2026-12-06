namespace CDInfoWorks.Domain.Output;

public enum ExistingFilePolicy { Fail, Ask, KeepBoth }
public sealed record OutputSettings(
    string RootDirectory,
    string AlbumDirectoryTemplate = "{AlbumArtist}/{AlbumTitle}",
    string TrackFileTemplate = "{TrackNumber:00} - {TrackTitle}",
    ExistingFilePolicy ExistingFilePolicy = ExistingFilePolicy.Fail);
public sealed record OutputPathPlan(string FullPath, bool AlreadyExists);
