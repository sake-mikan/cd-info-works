using System.Collections;
using Avalonia.Media;

namespace CDInfoWorks.Desktop.Localization;

/// <summary>
/// The fonts for characters the system font (Segoe UI on Windows) lacks, in the order of the display language.
/// Left to the system, the replacement is chosen run by run, and one sentence can end up in several typefaces or weights.
/// </summary>
/// <remarks>Avalonia keeps the list it gets at startup, so this one list changes its contents with the display language.</remarks>
internal sealed class UiFonts : IReadOnlyList<FontFallback>
{
    private static readonly string[] Japanese = ["Yu Gothic UI", "Meiryo UI", "Hiragino Sans", "Noto Sans CJK JP", "Noto Sans JP"];
    private static readonly string[] Korean = ["Malgun Gothic", "Apple SD Gothic Neo", "Noto Sans CJK KR", "Noto Sans KR"];
    private static readonly string[] Simplified = ["Microsoft YaHei UI", "PingFang SC", "Noto Sans CJK SC", "Noto Sans SC"];
    private static readonly string[] Traditional = ["Microsoft JhengHei UI", "PingFang TC", "Noto Sans CJK TC", "Noto Sans TC"];
    // Korean fonts lack many Japanese characters: only Hangul comes from them, so that a Japanese title keeps one typeface.
    private static readonly UnicodeRange Hangul = UnicodeRange.Parse("U+1100-11FF, U+3130-318F, U+A960-A97F, U+AC00-D7FF");

    internal static UiFonts Fallbacks { get; } = new();

    private volatile FontFallback[] current = For("ja");

    internal void Use(string language) => current = For(language);

    /// <summary>CD titles are often Japanese in every display language, so the Japanese fonts are always listed.</summary>
    internal static FontFallback[] For(string language) => language switch
    {
        "zh-Hans" => [.. Entries(Simplified), .. Entries(Japanese), .. Entries(Korean)],
        "zh-Hant" => [.. Entries(Traditional), .. Entries(Japanese), .. Entries(Korean)],
        _ => [.. Entries(Korean, Hangul), .. Entries(Japanese), .. Entries(Simplified), .. Entries(Traditional)]
    };

    private static IEnumerable<FontFallback> Entries(string[] names, UnicodeRange? range = null) => names.Select(name =>
        range is { } limited ? new FontFallback { FontFamily = new(name), UnicodeRange = limited } : new FontFallback { FontFamily = new(name) });

    public int Count => current.Length;
    public FontFallback this[int index] => current[index];
    public IEnumerator<FontFallback> GetEnumerator() => ((IEnumerable<FontFallback>)current).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
