using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Networking;

namespace CDInfoWorks.Infrastructure.Metadata;

public enum FreedbSubmitMode { Test, Submit }

/// <summary>The entry the server holds now for one category and disc ID.</summary>
public sealed record FreedbExistingEntry(string Category, string DiscId, int Revision, string Text,
    string ExtendedDisc, IReadOnlyDictionary<int, string> ExtendedTracks);

/// <summary>The xmcd text to send, with the revision it was built for.</summary>
public sealed record FreedbSubmission(string Category, string DiscId, int Revision, string Body, FreedbExistingEntry? Existing);

public sealed record FreedbSubmitResult(bool Success, int? Status, string Message);

/// <summary>
/// Sends an xmcd entry to freedb 日本語 with the classic freedb HTTP submit. A real submission is stored almost at once and
/// replaces the server's entry, so the caller reads the current entry first and shows the exact text before sending.
/// </summary>
public sealed partial class FreedbJapaneseSubmitter(HttpClient http, string version)
{
    public static readonly Uri SubmitUri = new("http://freedbtest.dyndns.org/~cddb/submit.cgi");
    private const string CddbEndpoint = "http://freedbtest.dyndns.org/~cddb/cddb.cgi";
    public const int MaximumLineBytes = 256;
    private const int MaximumResponseBytes = 16 * 1024;
    private const int MaximumEntryBytes = 256 * 1024;
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly Encoding Cp932 = CodePagesEncodingProvider.Instance.GetEncoding(932,
        EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;

    public static IReadOnlyList<string> Categories { get; } =
        ["blues", "classical", "country", "data", "folk", "jazz", "misc", "newage", "reggae", "rock", "soundtrack"];

    public static bool IsCategory(string? category) => category is not null && Categories.Contains(category, StringComparer.Ordinal);

    public static bool IsValidEmail(string? email) => email is { Length: > 0 and <= 254 } && EmailPattern().IsMatch(email);

    public static bool CanSubmit(DiscToc? toc) => MusicBrainz.MusicBrainzSubmission.CanSubmit(toc) &&
        (toc!.LeadOutLba + 150) / 75 - (toc.Tracks[0].StartLba + 150) / 75 <= ushort.MaxValue;

    /// <summary>Asks the server which categories hold this exact disc ID; the first one is the default category.</summary>
    public async Task<IReadOnlyList<string>> FindCategoriesAsync(DiscToc toc, CancellationToken cancellationToken)
    {
        var id = DiscIdentifiers.Freedb(toc);
        var lines = await GetLinesAsync(FreedbJapaneseProvider.QueryUri(toc, version), cancellationToken).ConfigureAwait(false);
        var code = Status(lines[0]);
        IEnumerable<string> hits = code switch
        {
            200 => [lines[0].Length > 4 ? lines[0][4..] : ""],
            210 or 211 => Body(lines),
            202 => [],
            _ => throw new InvalidDataException("Unexpected query response: " + Shorten(lines[0]))
        };
        return hits.Select(hit => hit.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length >= 2 && IsCategory(parts[0]) && string.Equals(parts[1], id, StringComparison.OrdinalIgnoreCase))
            .Select(parts => parts[0]).Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>Reads the server's entry for the category and disc ID, or null when there is none.</summary>
    public async Task<FreedbExistingEntry?> ReadAsync(string category, string discId, CancellationToken cancellationToken)
    {
        if (!IsCategory(category)) throw new ArgumentException("Unknown freedb category.", nameof(category));
        if (!DiscIdPattern().IsMatch(discId)) throw new ArgumentException("Invalid freedb disc ID.", nameof(discId));
        var lines = await GetLinesAsync(CommandUri($"cddb read {category} {discId}"), cancellationToken).ConfigureAwait(false);
        var code = Status(lines[0]);
        if (code == 401) return null;
        if (code != 210) throw new InvalidDataException("Unexpected read response: " + Shorten(lines[0]));
        var body = Body(lines).ToArray();
        var revision = 0;
        foreach (var line in body)
        {
            var match = RevisionPattern().Match(line);
            if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                revision = value;
        }
        var values = ParseValues(body);
        var tracks = new Dictionary<int, string>();
        foreach (var (key, value) in values)
            if (key.StartsWith("EXTT", StringComparison.Ordinal) &&
                int.TryParse(key.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                tracks[index] = value;
        return new(category, discId, revision, string.Join('\n', body), values.GetValueOrDefault("EXTD") ?? "", tracks);
    }

    /// <summary>Reads the current entry and builds the text to send, with its revision plus one (0 for a new entry).</summary>
    public async Task<FreedbSubmission> PrepareAsync(DiscToc toc, IReadOnlyDictionary<FieldKey, string> values, string category,
        CancellationToken cancellationToken)
    {
        var id = DiscIdentifiers.Freedb(toc);
        var existing = await ReadAsync(category, id, cancellationToken).ConfigureAwait(false);
        var revision = existing is null ? 0 : checked(existing.Revision + 1);
        return new(category, id, revision, BuildXmcd(toc, values, revision, version, existing), existing);
    }

    public async Task<FreedbSubmitResult> SubmitAsync(FreedbSubmission submission, string email, FreedbSubmitMode mode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(submission);
        if (!IsCategory(submission.Category)) throw new ArgumentException("Unknown freedb category.", nameof(submission));
        if (!DiscIdPattern().IsMatch(submission.DiscId)) throw new ArgumentException("Invalid freedb disc ID.", nameof(submission));
        if (!IsValidEmail(email)) throw new ArgumentException("A valid e-mail address is required.", nameof(email));
        using var request = new HttpRequestMessage(HttpMethod.Post, SubmitUri);
        request.Headers.TryAddWithoutValidation("User-Agent", "CDInfoWorks/" + version);
        request.Headers.TryAddWithoutValidation("Category", submission.Category);
        request.Headers.TryAddWithoutValidation("Discid", submission.DiscId);
        request.Headers.TryAddWithoutValidation("User-Email", email);
        request.Headers.TryAddWithoutValidation("Submit-Mode", mode == FreedbSubmitMode.Submit ? "submit" : "test");
        request.Headers.TryAddWithoutValidation("Charset", "UTF-8");
        request.Headers.TryAddWithoutValidation("X-Cddbd-Note", "Sent by CDInfoWorks " + version);
        request.Content = new ByteArrayContent(Utf8.GetBytes(submission.Body));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("text/plain") { CharSet = "UTF-8" };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        var bytes = await BoundedResponse.ReadAsync(response.Content, MaximumResponseBytes, timeout.Token).ConfigureAwait(false);
        var result = ParseResponse(Decode(bytes));
        if (!response.IsSuccessStatusCode && result.Success)
            return result with { Success = false };
        if (!response.IsSuccessStatusCode && result.Status is null)
            return new(false, (int)response.StatusCode, result.Message.Length > 0 ? result.Message
                : FormattableString.Invariant($"HTTP {(int)response.StatusCode}"));
        return result;
    }

    /// <summary>Reads the submit response: "200 …" is success, anything else is shown to the user as text.</summary>
    public static FreedbSubmitResult ParseResponse(string text)
    {
        var lines = (text ?? "").TrimStart('﻿').Replace("\r\n", "\n").Split('\n')
            .Select(line => new string(line.Where(c => !char.IsControl(c)).ToArray()).Trim()).Where(line => line.Length > 0).ToArray();
        var message = Shorten(string.Join('\n', lines.Take(5)));
        if (lines.Length == 0) return new(false, null, "");
        var first = lines[0];
        if (first.Length >= 3 && (first.Length == 3 || first[3] == ' ') &&
            int.TryParse(first.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var code))
            return new(code == 200, code, message);
        return new(false, null, message);
    }

    public static string BuildXmcd(DiscToc toc, IReadOnlyDictionary<FieldKey, string> values, int revision, string version,
        FreedbExistingEntry? existing = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (!CanSubmit(toc)) throw new NotSupportedException("freedb accepts only audio TOCs that start at track 1.");
        ArgumentOutOfRangeException.ThrowIfNegative(revision);
        string? Get(MetadataField field, int? track = null) => Single(values.GetValueOrDefault(new(field, track)));

        var text = new StringBuilder(4096).Append("# xmcd\n#\n# Track frame offsets:\n");
        foreach (var track in toc.Tracks)
            text.Append("#\t").Append((track.StartLba + 150).ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append("#\n# Disc length: ").Append(((toc.LeadOutLba + 150) / 75).ToString(CultureInfo.InvariantCulture))
            .Append(" seconds\n#\n# Revision: ").Append(revision.ToString(CultureInfo.InvariantCulture))
            .Append("\n# Submitted via: CDInfoWorks ").Append(Single(version)).Append("\n#\n");

        var trackArtists = toc.Tracks.Select(track => Get(MetadataField.TrackArtist, track.Number)).ToArray();
        var albumArtist = Get(MetadataField.AlbumArtist);
        if (albumArtist is null)
        {
            var distinct = trackArtists.OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            albumArtist = distinct.Length switch { 0 => null, 1 => distinct[0], _ => "Various Artists" };
        }
        var album = Get(MetadataField.AlbumTitle);
        var discTitle = albumArtist is null ? album ?? "" : album is null ? albumArtist : albumArtist + " / " + album;
        var year = YearPattern().Match(Get(MetadataField.ReleaseYear) ?? Get(MetadataField.ReleaseDate) ?? "");

        Line(text, "DISCID", DiscIdentifiers.Freedb(toc));
        Line(text, "DTITLE", discTitle);
        Line(text, "DYEAR", year.Success ? year.Groups[1].Value : "");
        Line(text, "DGENRE", Get(MetadataField.Genre) ?? "");
        for (var index = 0; index < toc.Tracks.Length; index++)
        {
            var title = Get(MetadataField.TrackTitle, toc.Tracks[index].Number) ?? "";
            var artist = trackArtists[index];
            if (artist is not null && !string.Equals(artist, albumArtist, StringComparison.Ordinal))
                title = artist + " / " + title;
            Line(text, FormattableString.Invariant($"TTITLE{index}"), title);
        }
        Line(text, "EXTD", existing?.ExtendedDisc ?? "");
        for (var index = 0; index < toc.Tracks.Length; index++)
            Line(text, FormattableString.Invariant($"EXTT{index}"), existing?.ExtendedTracks.GetValueOrDefault(index) ?? "");
        Line(text, "PLAYORDER", "");
        return text.ToString();
    }

    /// <summary>Writes KEY=value, repeating the key so that no line exceeds 256 bytes including its line feed.</summary>
    private static void Line(StringBuilder text, string key, string value)
    {
        var limit = MaximumLineBytes - Encoding.UTF8.GetByteCount(key) - 2; // '=' and '\n'
        var chunk = new StringBuilder();
        var bytes = 0;
        var wrote = false;
        foreach (var rune in value.EnumerateRunes())
        {
            string piece;
            if (rune.Value == '\\') piece = "\\\\";
            else if (rune.Value == '\n') piece = "\\n";
            else if (rune.Value == '\t') piece = "\\t";
            else if (Rune.IsControl(rune)) continue;
            else piece = rune.ToString();
            var size = Encoding.UTF8.GetByteCount(piece);
            if (bytes + size > limit)
            {
                text.Append(key).Append('=').Append(chunk).Append('\n');
                wrote = true;
                chunk.Clear();
                bytes = 0;
            }
            chunk.Append(piece);
            bytes += size;
        }
        if (chunk.Length > 0 || !wrote) text.Append(key).Append('=').Append(chunk).Append('\n');
    }

    /// <summary>Single-line values: line breaks and tabs become spaces, other control characters are removed.</summary>
    private static string? Single(string? value)
    {
        if (value is null) return null;
        var cleaned = new string(value.Select(c => c is '\r' or '\n' or '\t' ? ' ' : c).Where(c => !char.IsControl(c)).ToArray());
        cleaned = Spaces().Replace(cleaned, " ").Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    private static Dictionary<string, string> ParseValues(IEnumerable<string> body)
    {
        var values = new Dictionary<string, StringBuilder>(StringComparer.Ordinal);
        foreach (var line in body)
        {
            if (line.StartsWith('#')) continue;
            var separator = line.IndexOf('=');
            if (separator <= 0) continue;
            var key = line[..separator];
            if (!values.TryGetValue(key, out var value)) values[key] = value = new StringBuilder();
            value.Append(line.AsSpan(separator + 1));
        }
        return values.ToDictionary(pair => pair.Key, pair => Unescape(pair.Value.ToString()), StringComparer.Ordinal);
    }

    private static string Unescape(string value) => EscapePattern().Replace(value,
        match => match.Groups[1].Value switch { "n" => "\n", "t" => "\t", _ => "\\" });

    private Uri CommandUri(string command) => new(CddbEndpoint + "?cmd=" + Uri.EscapeDataString(command).Replace("%20", "+") +
        "&hello=anonymous+localhost+CDInfoWorks+" + Uri.EscapeDataString(version) + "&proto=6");

    private async Task<string[]> GetLinesAsync(Uri uri, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(FormattableString.Invariant($"HTTP {(int)response.StatusCode}"), null, response.StatusCode);
        var bytes = await BoundedResponse.ReadAsync(response.Content, MaximumEntryBytes, timeout.Token).ConfigureAwait(false);
        return Decode(bytes).TrimStart('﻿').Replace("\r\n", "\n").Split('\n');
    }

    private static string Decode(byte[] bytes)
    {
        try { return Utf8.GetString(bytes); }
        catch (DecoderFallbackException)
        {
            try { return Cp932.GetString(bytes); }
            catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
        }
    }

    private static int Status(string line) => line.Length >= 3 && (line.Length == 3 || line[3] == ' ') &&
        int.TryParse(line.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var code)
            ? code : throw new InvalidDataException("Not a CDDB response: " + Shorten(line));

    private static IEnumerable<string> Body(string[] lines)
    {
        var end = Array.IndexOf(lines, ".", 1);
        if (end < 0) throw new InvalidDataException("The CDDB response is incomplete.");
        for (var i = 1; i < end; i++) yield return lines[i].StartsWith("..", StringComparison.Ordinal) ? lines[i][1..] : lines[i];
    }

    private static string Shorten(string text) => text.Length > 500 ? text[..500] + "…" : text;

    [GeneratedRegex(@"\A[^@\s\x00-\x1f\x7f-￿]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+\z")]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"\A[0-9a-f]{8}\z")]
    private static partial Regex DiscIdPattern();

    [GeneratedRegex(@"\A#\s*Revision:\s*(\d{1,9})\s*\z")]
    private static partial Regex RevisionPattern();

    [GeneratedRegex(@"\A\s*(\d{4})(?:\D|\z)")]
    private static partial Regex YearPattern();

    [GeneratedRegex(@"\\([nt\\])")]
    private static partial Regex EscapePattern();

    [GeneratedRegex(@" {2,}")]
    private static partial Regex Spaces();
}
