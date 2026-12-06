using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Infrastructure.Metadata;

public static class CdPlayerIni
{
    public const string ProviderId = "cdplayer-ini";

    public static async Task<MetadataCandidate?> FindAsync(string path, DiscToc toc, string? volumeLabel, CancellationToken token)
    {
        if (!File.Exists(path) || toc.Tracks[0].Number != 1 || toc.Tracks.Any(t => t.Kind != TrackKind.Audio)) return null;
        var volumeId = HexId(volumeLabel);
        // Legacy CD Player uses the sum of packed MSF track start positions (three or more audio tracks).
        var tocId = toc.Tracks.Length >= 3 ? PackedMsfSum(toc) : null;
        if (volumeId is null && tocId is null) return null;
        using var file = File.OpenRead(path);
        if (file.Length > 4 * 1024 * 1024) throw new InvalidDataException("cdplayer.ini is too large.");
        var bytes = new byte[(int)file.Length];
        await file.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        var text = DecodeLegacyText(bytes);
        return Parse(text, path, toc.Tracks.Length, volumeId, tocId);
    }

    internal static string DecodeLegacyText(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe })) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.AsSpan().StartsWith(new byte[] { 0xfe, 0xff })) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { return CodePagesEncodingProvider.Instance.GetEncoding(932)!.GetString(bytes); }
    }

    private static MetadataCandidate? Parse(string text, string path, int count, string? volumeId, string? tocId)
    {
        var entries = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var duplicates = new HashSet<string>(StringComparer.Ordinal);
        Dictionary<string, string>? current = null;
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            line = line.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var id = HexId(line[1..^1]);
                current = null;
                if (id is null || (id != volumeId && id != tocId)) continue;
                current = new(StringComparer.OrdinalIgnoreCase);
                if (!entries.TryAdd(id, current)) { duplicates.Add(id); current = null; }
                continue;
            }
            var equals = line.IndexOf('=');
            if (current is not null && equals > 0 && line[0] is not (';' or '#'))
                current.TryAdd(line[..equals].Trim(), line[(equals + 1)..].Trim());
        }
        var idToRead = volumeId is not null && entries.ContainsKey(volumeId) ? volumeId : tocId;
        if (idToRead is null || duplicates.Contains(idToRead) || !entries.TryGetValue(idToRead, out var values) ||
            !int.TryParse(values.GetValueOrDefault("numtracks"), NumberStyles.None, CultureInfo.InvariantCulture, out var declared) ||
            declared != count || string.IsNullOrWhiteSpace(values.GetValueOrDefault("title"))) return null;

        var title = values["title"];
        var artist = values.GetValueOrDefault("artist");
        var fields = ImmutableDictionary.CreateBuilder<FieldKey, string>();
        fields[new(MetadataField.AlbumTitle)] = title;
        if (!string.IsNullOrWhiteSpace(artist)) fields[new(MetadataField.AlbumArtist)] = artist;
        var tracks = ImmutableArray.CreateBuilder<ReleaseTrack>();
        for (var i = 0; i < count; i++)
        {
            var name = values.GetValueOrDefault(i.ToString(CultureInfo.InvariantCulture));
            if (string.IsNullOrWhiteSpace(name)) continue;
            fields[new(MetadataField.TrackTitle, i + 1)] = name;
            tracks.Add(new(i + 1, (i + 1).ToString(CultureInfo.InvariantCulture), name, null, null, [], []));
        }
        return new MetadataCandidate(Guid.NewGuid(), new(ProviderId, idToRead, new Uri(Path.GetFullPath(path)), DateTimeOffset.UtcNow), fields.ToImmutable())
        {
            MatchKind = MetadataMatchKind.ExactDiscId,
            Release = new(idToRead, null, title, artist is null ? [] : [new(null, artist, null, "")],
                null, null, null, [], null, null, 1, 1, null, "CD", count, tracks.ToImmutable())
        };
    }

    public static string PackedMsfSum(DiscToc toc)
    {
        uint sum = 0;
        foreach (var track in toc.Tracks)
        {
            var frame = track.StartLba + 150;
            if (frame < 0) throw new NotSupportedException("Negative absolute CD frame.");
            sum = unchecked(sum + (uint)((frame / 4500 << 16) | (frame / 75 % 60 << 8) | (frame % 75)));
        }
        return sum.ToString("X", CultureInfo.InvariantCulture);
    }

    private static string? HexId(string? value) => value is { Length: >= 1 and <= 8 } &&
        uint.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id) ? id.ToString("X", CultureInfo.InvariantCulture) : null;
}
