using System.Globalization;
using System.Resources;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CDInfoWorks.Desktop.Localization;

public sealed record UiLanguage(string Code, string Name);

public sealed class LanguageCatalog
{
    private const long MaximumFileSize = 1024 * 1024;
    private static readonly Regex FormatItemPattern = new(@"\{\{|\{[0-9][^{}]*\}", RegexOptions.CultureInvariant);
    private static readonly Dictionary<string, LanguagePack> BuiltIn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ja"] = ReadBuiltIn("ja"),
        ["en"] = ReadBuiltIn("en")
    };
    private readonly Dictionary<string, LanguagePack> packs;

    private LanguageCatalog(Dictionary<string, LanguagePack> packs)
    {
        this.packs = packs;
        Languages = Array.AsReadOnly(packs.Values.OrderBy(pack => pack.Language.Code switch { "ja" => 0, "en" => 1, _ => 2 })
            .ThenBy(pack => pack.Language.Name, StringComparer.OrdinalIgnoreCase).Select(pack => pack.Language).ToArray());
    }

    public IReadOnlyList<UiLanguage> Languages { get; }

    public static LanguageCatalog Load(string directory)
    {
        var packs = new Dictionary<string, LanguagePack>(BuiltIn, StringComparer.OrdinalIgnoreCase);
        string[] paths;
        try { paths = Directory.GetFiles(directory, "*.json"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(packs); }

        foreach (var path in paths.Order(StringComparer.Ordinal))
        {
            var culture = ParseCulture(Path.GetFileNameWithoutExtension(path));
            if (culture is null) continue;
            try
            {
                using var stream = File.OpenRead(path);
                if (stream.Length is > 0 and <= MaximumFileSize)
                    packs[culture.Name] = ReadPack(stream, culture.Name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
                DecoderFallbackException or InvalidDataException or InvalidOperationException)
            {
                // Treat each file independently so a broken translation cannot prevent startup.
            }
        }
        return new(packs);
    }

    public CultureInfo ResolveCulture(string? preferred, CultureInfo systemCulture)
    {
        CultureInfo? Find(CultureInfo? culture)
        {
            for (var current = culture; current is not null && current.Name.Length > 0; current = current.Parent)
            {
                if (packs.ContainsKey(current.Name)) return current;
                // A bare "zh" names no script; Simplified is the most widely used one.
                if (current.Name.Equals("zh", StringComparison.OrdinalIgnoreCase) && packs.ContainsKey("zh-Hans"))
                    return CultureInfo.GetCultureInfo("zh-Hans");
            }
            return null;
        }

        return Find(ParseCulture(preferred)) ?? Find(systemCulture) ?? CultureInfo.GetCultureInfo("en");
    }

    public string Get(string key, CultureInfo culture)
    {
        for (var current = culture; current.Name.Length > 0; current = current.Parent)
        {
            if (Lookup(packs, current.Name, key) is { } translated) return translated;
            if (Lookup(BuiltIn, current.Name, key) is { } original) return original;
        }
        return Lookup(packs, "en", key) ?? DefaultText(key, culture);
    }

    public string Format(string key, CultureInfo culture, params object?[] arguments)
    {
        var original = DefaultText(key, culture);
        var translation = Get(key, culture);
        if (translation != original && FormatItems(original).SetEquals(FormatItems(translation)))
        {
            try
            {
                var formatted = CompositeFormat.Parse(translation);
                if (formatted.MinimumArgumentCount <= arguments.Length)
                    return string.Format(culture, formatted, arguments.AsSpan());
            }
            catch (FormatException) { }
        }
        return string.Format(culture, original, arguments);
    }

    private static HashSet<string> FormatItems(string text) => FormatItemPattern.Matches(text)
        .Select(match => match.Value).Where(value => value != "{{").ToHashSet(StringComparer.Ordinal);

    private static string DefaultText(string key, CultureInfo culture) =>
        Lookup(BuiltIn, culture.TwoLetterISOLanguageName, key) ?? Lookup(BuiltIn, "en", key) ??
        throw new MissingManifestResourceException(key);

    private static string? Lookup(Dictionary<string, LanguagePack> source, string code, string key) =>
        source.TryGetValue(code, out var pack) ? pack.Strings.GetValueOrDefault(key) : null;

    private static CultureInfo? ParseCulture(string? value)
    {
        if (value is not { Length: >= 2 and <= 63 } || value.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-'))
            return null;
        try { return CultureInfo.GetCultureInfo(value); }
        catch (CultureNotFoundException) { return null; }
    }

    private static LanguagePack ReadBuiltIn(string code)
    {
        using var stream = typeof(LanguageCatalog).Assembly.GetManifestResourceStream($"CDInfoWorks.Desktop.Language.{code}.json") ??
            throw new MissingManifestResourceException(code);
        return ReadPack(stream, code);
    }

    private static LanguagePack ReadPack(Stream stream, string code)
    {
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
        using var document = JsonDocument.Parse(reader.ReadToEnd());
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("name", out var display) ||
            display.ValueKind != JsonValueKind.String || display.GetString()?.Trim() is not { Length: > 0 and <= 80 } name ||
            name.Any(char.IsControl) || !root.TryGetProperty("strings", out var values) || values.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Invalid language file.");

        var strings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in values.EnumerateObject())
            if (entry.Value.ValueKind == JsonValueKind.String && entry.Value.GetString() is { Length: > 0 and <= 8192 } text &&
                !string.IsNullOrWhiteSpace(text) && !text.Contains('\0'))
                strings[entry.Name] = text;
        return new(new(code, name), strings);
    }

    private sealed record LanguagePack(UiLanguage Language, Dictionary<string, string> Strings);
}
