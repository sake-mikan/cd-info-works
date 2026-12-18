using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Metadata.MusicBrainz;
using CDInfoWorks.Infrastructure.Networking;

namespace CDInfoWorks.Infrastructure.Metadata.CdInfoMaster;

public enum SubmissionKind { New, Correction }

/// <summary>AccurateRip evidence as the server expects it: match, mismatch, not_found or not_checked.</summary>
public sealed record SubmissionEvidence(string AccurateRip, int? Confidence)
{
    public static SubmissionEvidence NotChecked { get; } = new("not_checked", null);
}

public sealed record SubmissionRequest(DiscToc Toc, IReadOnlyDictionary<FieldKey, string> Values, SubmissionKind Kind,
    string? TargetPublicId, SubmissionEvidence Evidence, string? Comment);

/// <summary>A payload, plus the fields that are too long and the required fields that are empty. It can be sent when both are empty.</summary>
public sealed record SubmissionPayload(string Json, IReadOnlyList<string> Problems, IReadOnlyList<string> Missing)
{
    public bool CanSend => Problems.Count == 0 && Missing.Count == 0;
}

public enum SubmissionOutcome { Accepted, Invalid, TermsOutdated, TicketRejected, Conflict, RateLimited, Unavailable, Failed }

public sealed record SubmissionResult(SubmissionOutcome Outcome, int Status, string? SubmissionId = null, string? Error = null,
    IReadOnlyList<string>? Fields = null, string? TermsVersion = null, TimeSpan? RetryAfter = null)
{
    /// <summary>The server did not keep the submission and it is worth sending the same payload again later.</summary>
    public bool KeepForRetry => Outcome is SubmissionOutcome.RateLimited or SubmissionOutcome.Unavailable or SubmissionOutcome.Failed;
}

/// <summary>
/// CD Info Master submissions (schema 1). Every submission is reviewed by a person before it is published.
/// The user proves they are human on the website, which hands a one-time ticket back to the application.
/// </summary>
public static partial class CdInfoMasterSubmission
{
    public const int Schema = 1;
    /// <summary>The submission terms version this build asks the user to accept.</summary>
    public const string TermsVersion = "2027-01-01";
    public const int MaximumPayloadBytes = 64 * 1024;
    private const int MaximumResponseBytes = 64 * 1024;
    private const int MaximumLeadOut = 540_000;
    private const int TextLimit = 500, ShortLimit = 100, CommentLimit = 2000;

    public static bool CanSubmit(DiscToc? toc) => MusicBrainzSubmission.CanSubmit(toc) && toc!.LeadOutLba + 150 <= MaximumLeadOut;

    public static SubmissionPayload BuildPayload(SubmissionRequest request, string clientVersion)
    {
        ArgumentNullException.ThrowIfNull(request);
        var toc = request.Toc;
        if (!CanSubmit(toc)) throw new NotSupportedException("Only audio TOCs that start at track 1 can be submitted.");
        if (!ClientVersionPattern().IsMatch(clientVersion)) throw new ArgumentException("Invalid client version.", nameof(clientVersion));
        var problems = new List<string>();
        var missing = new List<string>();
        string? Get(MetadataField field, int? track, string path, int limit, bool required = false)
        {
            var value = Clean(request.Values.GetValueOrDefault(new(field, track)));
            if (value is not null && value.Length > limit) problems.Add(path);
            if (value is null && required) missing.Add(path);
            return value;
        }

        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions
               { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            json.WriteStartObject();
            json.WriteNumber("schema", Schema);
            json.WriteString("terms_version", TermsVersion);
            json.WriteStartObject("client");
            json.WriteString("name", "CDInfoWorks");
            json.WriteString("version", clientVersion);
            json.WriteEndObject();
            json.WriteString("kind", request.Kind == SubmissionKind.Correction ? "correction" : "new");
            var target = Clean(request.TargetPublicId);
            if (target is not null && !PublicIdPattern().IsMatch(target)) target = null;
            WriteOptional(json, "target_public_id", target);

            json.WriteStartObject("toc");
            json.WriteNumber("first_track", 1);
            json.WriteNumber("last_track", toc.Tracks.Length);
            json.WriteStartArray("track_offsets");
            foreach (var track in toc.Tracks) json.WriteNumberValue(track.StartLba + 150);
            json.WriteEndArray();
            json.WriteNumber("leadout_offset", toc.LeadOutLba + 150);
            json.WriteEndObject();

            json.WriteStartObject("disc_ids");
            json.WriteString("musicbrainz", DiscIdentifiers.MusicBrainz(toc));
            json.WriteString("freedb", DiscIdentifiers.Freedb(toc));
            json.WriteEndObject();

            json.WriteStartObject("identifiers");
            var barcode = Clean(request.Values.GetValueOrDefault(new(MetadataField.Barcode)));
            WriteOptional(json, "jan", barcode is not null && ValidJan(barcode) ? barcode : null);
            json.WriteNull("mcn");
            WriteOptional(json, "catalog_number", Get(MetadataField.CatalogNumber, null, "identifiers.catalog_number", ShortLimit));
            json.WriteEndObject();

            json.WriteStartObject("album");
            WriteOptional(json, "title", Get(MetadataField.AlbumTitle, null, "album.title", TextLimit, required: true));
            WriteOptional(json, "artist", Get(MetadataField.AlbumArtist, null, "album.artist", TextLimit));
            WriteOptional(json, "artist_sort", Get(MetadataField.AlbumArtistSort, null, "album.artist_sort", TextLimit));
            WriteOptional(json, "release_date", ReleaseDate(request.Values));
            var (discNumber, discCount) = Disc(request.Values.GetValueOrDefault(new(MetadataField.DiscNumber)));
            WriteOptional(json, "disc_number", discNumber);
            WriteOptional(json, "disc_count", discCount);
            WriteOptional(json, "genre", Get(MetadataField.Genre, null, "album.genre", ShortLimit));
            json.WriteEndObject();

            json.WriteStartArray("tracks");
            for (var index = 0; index < toc.Tracks.Length; index++)
            {
                var number = toc.Tracks[index].Number;
                var path = FormattableString.Invariant($"tracks[{index}]");
                json.WriteStartObject();
                json.WriteNumber("number", number);
                WriteOptional(json, "title", Get(MetadataField.TrackTitle, number, path + ".title", TextLimit, required: true));
                WriteOptional(json, "artist", Get(MetadataField.TrackArtist, number, path + ".artist", TextLimit));
                WriteOptional(json, "isrc", Isrc(request.Values.GetValueOrDefault(new(MetadataField.Isrc, number))));
                WriteOptional(json, "composer", Get(MetadataField.Composer, number, path + ".composer", TextLimit));
                WriteOptional(json, "lyricist", Get(MetadataField.Lyricist, number, path + ".lyricist", TextLimit));
                WriteOptional(json, "arranger", Get(MetadataField.Arranger, number, path + ".arranger", TextLimit));
                json.WriteEndObject();
            }
            json.WriteEndArray();

            json.WriteStartObject("evidence");
            var evidence = request.Evidence ?? SubmissionEvidence.NotChecked;
            json.WriteString("accuraterip", evidence.AccurateRip is "match" or "mismatch" or "not_found" ? evidence.AccurateRip : "not_checked");
            WriteOptional(json, "accuraterip_confidence", evidence.AccurateRip == "not_checked" ? null : evidence.Confidence);
            json.WriteEndObject();

            var comment = Clean(request.Comment, keepLineBreaks: true);
            if (comment is not null && comment.Length > CommentLimit) problems.Add("comment");
            WriteOptional(json, "comment", comment);
            json.WriteEndObject();
        }
        if (buffer.Length > MaximumPayloadBytes) problems.Add("payload");
        return new(Encoding.UTF8.GetString(buffer.ToArray()), problems, missing);
    }

    /// <summary>A random value for one verification round trip (32 URL-safe characters).</summary>
    public static string NewNonce() => Base64Url(RandomNumberGenerator.GetBytes(24));

    public static Uri VerifyUri(Uri baseUrl, string nonce, DiscToc toc, string? title, int? port)
    {
        if (!NoncePattern().IsMatch(nonce)) throw new ArgumentException("Invalid nonce.", nameof(nonce));
        if (port is < 1024 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        var query = new List<string>
        {
            "nonce=" + nonce,
            "disc_id=" + Uri.EscapeDataString(DiscIdentifiers.MusicBrainz(toc)),
            "tracks=" + toc.Tracks.Length.ToString(CultureInfo.InvariantCulture)
        };
        if (Clean(title) is { } text)
        {
            var info = new StringInfo(text);
            query.Add("title=" + Uri.EscapeDataString(info.LengthInTextElements > 40 ? info.SubstringByTextElements(0, 40) : text));
        }
        if (port is { } value) query.Add("port=" + value.ToString(CultureInfo.InvariantCulture));
        return new Uri(baseUrl, "/submit/verify?" + string.Join("&", query));
    }

    /// <summary>True when the site asked for a terms version later than the one this build sends (versions are ISO dates).</summary>
    public static bool IsNewerTerms(string? required) =>
        required is { Length: 10 } && DateOnly.TryParseExact(required, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) &&
        string.CompareOrdinal(required, TermsVersion) > 0;

    public static bool ValidTicket(string? ticket) => ticket is not null && TicketPattern().IsMatch(ticket);

    public static async Task<SubmissionResult> SubmitAsync(HttpClient http, Uri baseUrl, string ticket, Guid idempotencyKey,
        string payload, string clientVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (!CdInfoMasterProvider.ValidBaseUrl(baseUrl)) throw new ArgumentException("Invalid base URL.", nameof(baseUrl));
        if (!ValidTicket(ticket)) throw new ArgumentException("Invalid ticket.", nameof(ticket));
        var body = Encoding.UTF8.GetBytes(payload);
        if (body.Length > MaximumPayloadBytes) throw new ArgumentException("Payload is too large.", nameof(payload));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUrl, "/api/v1/submissions"));
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ticket);
            message.Headers.Add("Idempotency-Key", idempotencyKey.ToString("D"));
            message.Headers.UserAgent.Add(new ProductInfoHeaderValue("CDInfoWorks", clientVersion));
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            message.Content = new ByteArrayContent(body);
            message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
            using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var retryAfter = response.Headers.RetryAfter is { } retry
                ? retry.Delta ?? (retry.Date is { } date ? date - DateTimeOffset.UtcNow : null) : null;
            if (retryAfter < TimeSpan.Zero) retryAfter = TimeSpan.Zero;
            Response? parsed = null;
            try
            {
                var bytes = await BoundedResponse.ReadAsync(response.Content, MaximumResponseBytes, timeout.Token).ConfigureAwait(false);
                if (bytes.Length > 0) parsed = JsonSerializer.Deserialize<Response>(bytes, JsonOptions);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException) { }
            return Interpret(status, parsed, retryAfter);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { return new(SubmissionOutcome.Failed, 0, Error: "timeout"); }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        { return new(SubmissionOutcome.Failed, 0, Error: "network"); }
    }

    internal static SubmissionResult Interpret(int status, Response? body, TimeSpan? retryAfter) => status switch
    {
        202 or 200 when body?.SubmissionId is { } id && SubmissionIdPattern().IsMatch(id) =>
            new(SubmissionOutcome.Accepted, status, SubmissionId: id),
        400 when body?.Error == "terms_outdated" => new(SubmissionOutcome.TermsOutdated, status, Error: body.Error, TermsVersion: body.TermsVersion),
        400 => new(SubmissionOutcome.Invalid, status, Error: body?.Error, Fields: body?.Fields?.Where(f => f is not null).Select(f => f!).Take(50).ToArray()),
        401 => new(SubmissionOutcome.TicketRejected, status, Error: body?.Error),
        409 => new(SubmissionOutcome.Conflict, status, Error: body?.Error),
        429 => new(SubmissionOutcome.RateLimited, status, Error: body?.Error, RetryAfter: retryAfter),
        503 => new(SubmissionOutcome.Unavailable, status, Error: body?.Error, RetryAfter: retryAfter),
        // Anything else (a site without the submission API, a proxy page, a 2xx without a receipt) was not taken.
        _ => new(SubmissionOutcome.Failed, status, Error: body?.Error ?? "unexpected_response", RetryAfter: retryAfter)
    };

    internal sealed record Response(string? SubmissionId, string? Status, string? Error, string?[]? Fields, string? TermsVersion);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    internal static bool ValidJan(string value)
    {
        if (value.Length is not (8 or 13) || !value.All(char.IsAsciiDigit)) return false;
        var sum = 0;
        for (var i = 0; i < value.Length - 1; i++)
        {
            var digit = value[value.Length - 2 - i] - '0';
            sum += i % 2 == 0 ? digit * 3 : digit;
        }
        return (10 - sum % 10) % 10 == value[^1] - '0';
    }

    internal static string? Isrc(string? value)
    {
        var text = Clean(value)?.Replace("-", "").ToUpperInvariant();
        return text is not null && IsrcPattern().IsMatch(text) ? text : null;
    }

    private static string? ReleaseDate(IReadOnlyDictionary<FieldKey, string> values)
    {
        var date = MusicBrainzSubmission.ParseDate(Clean(values.GetValueOrDefault(new(MetadataField.ReleaseDate))))
            ?? MusicBrainzSubmission.ParseDate(Clean(values.GetValueOrDefault(new(MetadataField.ReleaseYear))));
        if (date is not { } d) return null;
        var text = d.Year.ToString("0000", CultureInfo.InvariantCulture);
        if (d.Month is { } month) text += "-" + month.ToString("00", CultureInfo.InvariantCulture);
        if (d.Day is { } day) text += "-" + day.ToString("00", CultureInfo.InvariantCulture);
        return text;
    }

    internal static (int? Number, int? Count) Disc(string? value)
    {
        var match = DiscPattern().Match(Clean(value) ?? "");
        if (!match.Success) return (null, null);
        var number = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        int? count = match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : null;
        if (number is < 1 or > 99 || count is < 1 or > 99 || count < number) return (null, null);
        return (number, count);
    }

    private static string? Clean(string? text, bool keepLineBreaks = false)
    {
        if (text is null) return null;
        text = new string(text.Where(c => !char.IsControl(c) || keepLineBreaks && c == '\n').ToArray()).Trim()
            .Normalize(NormalizationForm.FormC);
        return text.Length == 0 ? null : text;
    }

    private static void WriteOptional(Utf8JsonWriter json, string name, string? value)
    {
        if (value is null) json.WriteNull(name); else json.WriteString(name, value);
    }

    private static void WriteOptional(Utf8JsonWriter json, string name, int? value)
    {
        if (value is { } number) json.WriteNumber(name, number); else json.WriteNull(name);
    }

    internal static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [GeneratedRegex("^[A-Za-z0-9_-]{16,64}$")] private static partial Regex NoncePattern();
    [GeneratedRegex("^[A-Za-z0-9_-]{43}$")] private static partial Regex TicketPattern();
    [GeneratedRegex("^sub_[0-9a-f]{24}$")] private static partial Regex SubmissionIdPattern();
    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")] private static partial Regex PublicIdPattern();
    [GeneratedRegex(@"^[0-9A-Za-z.+-]{1,30}$")] private static partial Regex ClientVersionPattern();
    [GeneratedRegex("^[A-Z]{2}[A-Z0-9]{3}[0-9]{7}$")] private static partial Regex IsrcPattern();
    [GeneratedRegex(@"^(\d{1,2})(?:\s*/\s*(\d{1,2}))?$")] private static partial Regex DiscPattern();
}
