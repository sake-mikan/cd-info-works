using Avalonia.Media;

namespace CDInfoWorks.Desktop.Localization;

/// <summary>
/// Names the text font for each display language. Without this, characters missing from the system font are
/// replaced run by run, and one Japanese sentence can end up in two different typefaces.
/// </summary>
internal static class UiFonts
{
    /// <summary>The Fluent theme's resource for the font of windows and pop-ups.</summary>
    internal const string ResourceKey = "ContentControlThemeFontFamily";

    private const string Japanese = "Yu Gothic UI, Meiryo UI, Hiragino Sans, Noto Sans CJK JP, Noto Sans JP";
    private const string Korean = "Malgun Gothic, Apple SD Gothic Neo, Noto Sans CJK KR, Noto Sans KR";
    private const string Simplified = "Microsoft YaHei UI, PingFang SC, Noto Sans CJK SC, Noto Sans SC";
    private const string Traditional = "Microsoft JhengHei UI, PingFang TC, Noto Sans CJK TC, Noto Sans TC";

    // Comes first: Yu Gothic UI and Malgun Gothic draw the backslash in paths as a yen or won sign.
    private static readonly string Latin = $"Segoe UI, {FontFamily.DefaultFontFamilyName}";

    /// <summary>CD titles are often Japanese in every display language, so the Japanese fonts always follow.</summary>
    internal static string NamesFor(string language) => language switch
    {
        "ja" => $"{Latin}, {Japanese}",
        "ko" => $"{Latin}, {Korean}, {Japanese}",
        "zh-Hans" => $"{Latin}, {Simplified}, {Japanese}",
        "zh-Hant" => $"{Latin}, {Traditional}, {Japanese}",
        _ => $"{Latin}, {Japanese}"
    };

    internal static FontFamily For(string language) => new(NamesFor(language));
}
