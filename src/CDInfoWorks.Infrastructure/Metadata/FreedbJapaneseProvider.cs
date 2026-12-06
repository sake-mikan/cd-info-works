using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Networking;

namespace CDInfoWorks.Infrastructure.Metadata;

public sealed class FreedbJapaneseProvider(HttpClient http, string version = "1.6.5") : IMetadataProvider
{
    private const string Endpoint = "http://freedbtest.dyndns.org:80/~cddb/cddb.cgi";
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly Encoding Cp932 = CodePagesEncodingProvider.Instance.GetEncoding(932,
        EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;

    public ProviderDescriptor Descriptor { get; } = new(MetadataProviderIds.FreedbJapanese, new(true, false, false, false));

    public static Uri QueryUri(DiscToc toc, string version = "1.6.5")
    {
        var id = DiscIdentifiers.Freedb(toc);
        var frames = toc.Tracks.Select(t => (t.StartLba + 150).ToString(CultureInfo.InvariantCulture));
        return CommandUri(FormattableString.Invariant($"cddb query {id} {toc.Tracks.Length} {string.Join(' ', frames)} {(toc.LeadOutLba + 150) / 75}"), version);
    }

    public async Task<IReadOnlyList<MetadataCandidate>> SearchAsync(MetadataQuery query, CancellationToken cancellationToken)
    {
        var toc = query.Toc ?? throw new ArgumentException("A TOC is required.", nameof(query));
        var lines = await GetLinesAsync(QueryUri(toc, version), cancellationToken).ConfigureAwait(false);
        var code = Status(lines[0]);
        if (code == 202) return [];
        var hits = code switch
        {
            200 => [ParseHit(lines[0].Length > 4 ? lines[0][4..] : "")],
            210 or 211 => Body(lines).Select(ParseHit).Distinct().ToArray(),
            _ => throw InvalidResponse()
        };
        if (hits.Length == 0 || hits.Length > 64) throw InvalidResponse();
        var kind = code == 211 ? MetadataMatchKind.FuzzyToc : MetadataMatchKind.ExactDiscId;
        var candidates = new List<MetadataCandidate>(hits.Length);
        foreach (var hit in hits)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var uri = CommandUri($"cddb read {hit.Category} {hit.Id}", version);
            var entry = await GetLinesAsync(uri, cancellationToken).ConfigureAwait(false);
            if (Status(entry[0]) != 210 || entry[0].Length <= 4 || ParseHit(entry[0][4..]) != hit) throw InvalidResponse();
            candidates.Add(MapEntry(hit, uri, Body(entry), kind));
        }
        return candidates;
    }

    private static Uri CommandUri(string command, string version) => new(Endpoint + "?cmd=" + Uri.EscapeDataString(command).Replace("%20", "+") +
        "&hello=anonymous+localhost+CDInfoWorks+" + Uri.EscapeDataString(version) + "&proto=6");

    private async Task<string[]> GetLinesAsync(Uri uri, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new MetadataProviderException(MetadataProviderError.Http, (int)response.StatusCode);
            var bytes = await BoundedResponse.ReadAsync(response.Content, 256 * 1024, timeout.Token).ConfigureAwait(false);
            string text;
            try { text = Utf8.GetString(bytes); }
            catch (DecoderFallbackException) { text = Cp932.GetString(bytes); }
            return text.TrimStart('\uFEFF').Replace("\r\n", "\n").Split('\n');
        }
        catch (InvalidDataException) { throw InvalidResponse(); }
        catch (DecoderFallbackException) { throw InvalidResponse(); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new MetadataProviderException(MetadataProviderError.Timeout); }
        catch (HttpRequestException) { throw new MetadataProviderException(MetadataProviderError.Network); }
        catch (IOException) { throw new MetadataProviderException(MetadataProviderError.Network); }
    }

    private static int Status(string line) => line.Length >= 3 && (line.Length == 3 || line[3] == ' ') &&
        int.TryParse(line.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var code) ? code : throw InvalidResponse();

    private static (string Category, string Id) ParseHit(string line)
    {
        var parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !Regex.IsMatch(parts[0], @"\A[a-z]{1,16}\z") || !Regex.IsMatch(parts[1], @"\A[0-9a-fA-F]{8}\z"))
            throw InvalidResponse();
        return (parts[0], parts[1].ToLowerInvariant());
    }

    private static IEnumerable<string> Body(string[] lines)
    {
        var end = Array.IndexOf(lines, ".", 1);
        if (end < 0) throw InvalidResponse();
        for (var i = 1; i < end; i++) yield return lines[i].StartsWith("..", StringComparison.Ordinal) ? lines[i][1..] : lines[i];
    }

    private static MetadataCandidate MapEntry((string Category, string Id) hit, Uri uri, IEnumerable<string> body, MetadataMatchKind kind)
    {
        var values = new Dictionary<string, StringBuilder>(StringComparer.Ordinal);
        foreach (var line in body)
        {
            if (line.StartsWith('#') || !line.Contains('=')) continue;
            var separator = line.IndexOf('=');
            var key = line[..separator];
            if (!values.TryGetValue(key, out var value)) values[key] = value = new StringBuilder();
            value.Append(line.AsSpan(separator + 1));
        }
        string? Get(string key) => values.TryGetValue(key, out var value) ? Regex.Replace(value.ToString(), @"\\([nt\\])",
            match => match.Groups[1].Value switch { "n" => "\n", "t" => "\t", _ => "\\" }) : null;

        var discTitle = Get("DTITLE");
        if (string.IsNullOrWhiteSpace(discTitle)) throw InvalidResponse();
        var parts = discTitle.Split(" / ", 2);
        var title = parts[^1];
        var artists = parts.Length == 2 ? ImmutableArray.Create(new ArtistCredit(null, parts[0], null, "")) : [];
        var recordId = $"{hit.Category}/{hit.Id}";
        var date = Get("DYEAR");
        var fields = ImmutableDictionary.CreateBuilder<FieldKey, string>();
        void Add(MetadataField field, string? value, int? position = null)
        { if (!string.IsNullOrWhiteSpace(value)) fields[new(field, position)] = value; }
        Add(MetadataField.AlbumTitle, title);
        Add(MetadataField.AlbumArtist, artists.FirstOrDefault()?.Name);
        Add(MetadataField.ReleaseDate, date);
        Add(MetadataField.Genre, Get("DGENRE"));
        var tracks = ImmutableArray.CreateBuilder<ReleaseTrack>();
        for (var index = 0; index < 99; index++)
        {
            var track = Get($"TTITLE{index}");
            if (string.IsNullOrWhiteSpace(track)) continue;
            var number = index + 1;
            Add(MetadataField.TrackTitle, track, number);
            tracks.Add(new(number, number.ToString(CultureInfo.InvariantCulture), track, null, null, [], []));
        }
        return new MetadataCandidate(Guid.NewGuid(), new(MetadataProviderIds.FreedbJapanese, recordId, uri, DateTimeOffset.UtcNow), fields.ToImmutable())
        {
            MatchKind = kind,
            Release = new(recordId, null, title, artists, date, null, null, [], hit.Category, null,
                1, 1, null, "CD", null, tracks.ToImmutable())
        };
    }

    private static MetadataProviderException InvalidResponse() => new(MetadataProviderError.InvalidResponse);
}
