using Avalonia.Styling;

namespace CDInfoWorks.Desktop.Settings;

internal static class DesktopThemes
{
    public const string ClassicBlue = "classic-blue";
    public const string Dark = "dark";

    public static IReadOnlyList<(string Id, string LabelKey, ThemeVariant Variant)> Options { get; } =
        [(ClassicBlue, "ThemeClassicBlue", ThemeVariant.Light), (Dark, "ThemeDark", ThemeVariant.Dark)];

    public static string Normalize(string? id) => Options.Any(theme => theme.Id == id) ? id! : ClassicBlue;
    public static ThemeVariant VariantFor(string id) => Options.First(theme => theme.Id == Normalize(id)).Variant;
}
