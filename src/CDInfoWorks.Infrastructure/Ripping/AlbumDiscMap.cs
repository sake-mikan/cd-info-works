using System.Text.Json;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Infrastructure.Exporting;
using CDInfoWorks.Infrastructure.Metadata;

namespace CDInfoWorks.Infrastructure.Ripping;

public sealed record AlbumDiscMap(DiscToc Toc, IReadOnlyDictionary<int, string> Files)
{
    public const string FileName = "cdinfo-album.json";

    internal Task WriteAsync(Stream stream, CancellationToken token) => JsonSerializer.SerializeAsync(stream,
        new Map(1, DiscIdentifiers.MusicBrainz(Toc), Toc.LeadOutLba, [.. Toc.Tracks], new(Files)), cancellationToken: token);

    public static async Task<AlbumDiscMap?> ReadFolderAsync(string folder, CancellationToken token = default)
    {
        var path = Path.Combine(folder, FileName);
        if (File.Exists(path))
        {
            var map = await ReadAsync<Map>(path, token).ConfigureAwait(false);
            if (map is not { Version: 1, Toc: { }, Files: { } }) throw InvalidMap();
            return Validate(new(map.Toc, map.LeadOutLba), map.DiscId, map.Files);
        }

        path = Path.Combine(folder, "rip.json");
        if (!File.Exists(path)) return null;
        var rip = await ReadAsync<LegacyRip>(path, token).ConfigureAwait(false);
        if (rip is not { Method: "two agreeing reads per block", Tracks.Length: >= 1 and <= 99 }) throw InvalidMap();
        var position = (long)rip.LeadOutLba;
        var toc = new TocTrack[rip.Tracks.Length];
        var files = new Dictionary<int, string>();
        for (var i = rip.Tracks.Length - 1; i >= 0; i--)
        {
            var number = i + 1;
            var name = FormattableString.Invariant($"Track{number:00}.wav");
            if (rip.Tracks[i] is not { Samples: > 0 } track || track.TrackNumber != number || track.File != name ||
                track.Samples % CdWave.FramesPerSector != 0) throw InvalidMap();
            position -= track.Samples / CdWave.FramesPerSector;
            if (position is < 0 or > int.MaxValue) throw InvalidMap();
            toc[i] = new(number, (int)position, TrackKind.Audio, false);
            files.Add(number, name);
        }
        return Validate(new(toc, rip.LeadOutLba), rip.MusicBrainzDiscId, files);
    }

    private static AlbumDiscMap Validate(DiscToc toc, string? id, Dictionary<int, string> files)
    {
        if (!RepeatedReadRipper.Supports(toc) || id != DiscIdentifiers.MusicBrainz(toc) || files.Count != toc.Tracks.Length ||
            files.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Count ||
            toc.Tracks.Any(track => !files.TryGetValue(track.Number, out var name) || name is null ||
                !FfmpegAlbumExporter.ValidStem(Path.GetFileNameWithoutExtension(name)) || name != Path.GetFileName(name) ||
                !AudioTagEditor.Supports(name))) throw InvalidMap();
        return new(toc, files);
    }

    private static async Task<T?> ReadAsync<T>(string path, CancellationToken token)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 4 * 1024 * 1024) throw InvalidMap();
        return await JsonSerializer.DeserializeAsync<T>(stream, cancellationToken: token).ConfigureAwait(false);
    }

    private static InvalidDataException InvalidMap() => new("The saved disc or track mapping is invalid.");
    private sealed record Map(int Version, string? DiscId, int LeadOutLba, TocTrack[]? Toc, Dictionary<int, string>? Files);
    private sealed record LegacyRip(string? Method, string? MusicBrainzDiscId, int LeadOutLba, LegacyTrack?[]? Tracks);
    private sealed record LegacyTrack(int TrackNumber, string? File, long Samples);
}
