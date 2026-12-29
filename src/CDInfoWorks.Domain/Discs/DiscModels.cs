using System.Collections.Immutable;

namespace CDInfoWorks.Domain.Discs;

public sealed record DriveId(string Value);
public sealed record CdDrive(DriveId Id, string DisplayName, string? Vendor, string? Model)
{
    /// <summary>False when the ID is an internal number rather than a drive letter or path.</summary>
    public bool IdIsReadable { get; init; } = true;
    /// <summary>Drive letter or path and model, without the vendor, for places too narrow for <see cref="DisplayName"/>.</summary>
    public string ShortName => string.IsNullOrWhiteSpace(Model) || !IdIsReadable ? DisplayName : $"{Id.Value} {Model}";
}
public enum TrackKind { Audio, Data }
// LBA is a signed sector address. Negative LBAs may represent the lead-in/pregap.
// Audio: 75 sectors/sec, 2352 bytes/sector, 588 stereo samples/sector.
public sealed record TocTrack(int Number, int StartLba, TrackKind Kind, bool PreEmphasis);

public sealed class DiscToc
{
    public const int SectorsPerSecond = 75;
    public ImmutableArray<TocTrack> Tracks { get; }
    public int LeadOutLba { get; }
    public long TrackLengthSectors(int index) =>
        (long)(index + 1 == Tracks.Length ? LeadOutLba : Tracks[index + 1].StartLba) - Tracks[index].StartLba;
    public long TrackDurationMilliseconds(int index) =>
        TrackLengthSectors(index) * 1000 / SectorsPerSecond;

    public DiscToc(IEnumerable<TocTrack> tracks, int leadOutLba)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        Tracks = tracks.ToImmutableArray();
        if (Tracks.Length is < 1 or > 99)
            throw new ArgumentException("A TOC must contain 1 to 99 tracks.", nameof(tracks));
        for (var i = 0; i < Tracks.Length; i++)
        {
            var track = Tracks[i];
            if (track is null)
                throw new ArgumentException("TOC tracks must not be null.", nameof(tracks));
            if (track.Number is < 1 or > 99 || !Enum.IsDefined(track.Kind) ||
                (i > 0 && (track.Number != Tracks[i - 1].Number + 1 ||
                           track.StartLba <= Tracks[i - 1].StartLba)))
                throw new ArgumentException("Invalid TOC track order or type.", nameof(tracks));
        }
        if (leadOutLba <= Tracks[^1].StartLba)
            throw new ArgumentOutOfRangeException(nameof(leadOutLba));
        LeadOutLba = leadOutLba;
    }
}
