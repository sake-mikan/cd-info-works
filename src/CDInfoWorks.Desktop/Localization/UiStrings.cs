using System.Globalization;
namespace CDInfoWorks.Desktop.Localization;

public static class UiStrings
{
    private static readonly LanguageCatalog Catalog = LanguageCatalog.Load(Path.Combine(AppContext.BaseDirectory, "Language"));

    public static IReadOnlyList<UiLanguage> Languages => Catalog.Languages;
    public static CultureInfo ResolveCulture(string? language) => Catalog.ResolveCulture(language, CultureInfo.CurrentUICulture);
    public static string Get(string key, CultureInfo culture) => Catalog.Get(key, culture);
    public static string Format(string key, CultureInfo culture, params object?[] arguments) => Catalog.Format(key, culture, arguments);
}
