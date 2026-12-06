using System.Globalization;
using CDInfoWorks.Desktop.Localization;
using CDInfoWorks.Desktop.Settings;
using CDInfoWorks.Desktop.ViewModels;

namespace CDInfoWorks.Tests;

public sealed class DesktopTests
{
    [Fact]
    public void LegacyMusicBrainzContactDoesNotPreventSettingsFromLoadingAndIsOmittedOnSave()
    {
        var directory = Directory.CreateTempSubdirectory("cdinfoworks-contact-");
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            File.WriteAllText(path, """{"Contact":"former@example.invalid","AutoLookupMusicBrainz":false}""");
            var store = new DesktopSettingsStore(path);
            var settings = store.Load();
            Assert.Equal(false, settings.AutoLookupMusicBrainz);

            store.Save(settings);
            Assert.DoesNotContain("\"Contact\"", File.ReadAllText(path));
            Assert.Equal(false, store.Load().AutoLookupMusicBrainz);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void ResetSettingsRestoresDefaultsOnDiskAndInTheApplication()
    {
        var directory = Directory.CreateTempSubdirectory("cdinfoworks-reset-");
        try
        {
            var store = new DesktopSettingsStore(Path.Combine(directory.FullName, "settings.json"));
            const string discId = "fixture-disc-1";
            var choices = new DiscChoicesStore(Path.Combine(directory.FullName, "disc-choices"));
            choices.Save(discId, new SavedDiscChoices([], [], "Remembered album"));
            store.Save(new DesktopSettings { OutputDirectory = directory.FullName, Theme = "dark", AutoVerify = false });
            var model = new MainWindowViewModel { ChoicesStore = choices };
            model.ApplySettings(store.Load());
            var settings = new SettingsViewModel(model, store) { FormatIndex = -1 };

            Assert.True(settings.TryReset());
            Assert.Equal(new DesktopSettings(), store.Load());
            Assert.Equal(DesktopThemes.ClassicBlue, model.ThemeId);
            Assert.True(model.AutoVerify);
            Assert.Equal("Remembered album", choices.Load(discId)?.Title);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void SavingSettingsKeepsTheStartupFfmpegChoiceAndResetAsksAgain()
    {
        var directory = Directory.CreateTempSubdirectory("cdinfoworks-ffmpeg-prompt-");
        try
        {
            var store = new DesktopSettingsStore(Path.Combine(directory.FullName, "settings.json"));
            store.Save(new DesktopSettings { OutputDirectory = directory.FullName, SkipFfmpegStartupPrompt = true });
            var model = new MainWindowViewModel();
            model.ApplySettings(store.Load());
            Assert.True(model.SkipFfmpegStartupPrompt);
            var settings = new SettingsViewModel(model, store);
            Assert.True(settings.TrySave());
            Assert.True(store.Load().SkipFfmpegStartupPrompt);
            Assert.True(settings.TryReset());
            Assert.False(store.Load().SkipFfmpegStartupPrompt);
            Assert.False(model.SkipFfmpegStartupPrompt);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void LegacyPreferencesAreImportedWithoutReplacingCurrentFilesOrRestoringDeletedChoices()
    {
        var directory = Directory.CreateTempSubdirectory("cdinfoworks-migrate-");
        try
        {
            var legacy = Path.Combine(directory.FullName, "DiscStudio");
            var current = Path.Combine(directory.FullName, "CDInfoWorks");
            var oldChoices = Directory.CreateDirectory(Path.Combine(legacy, "disc-choices"));
            var newChoices = Directory.CreateDirectory(Path.Combine(current, "disc-choices"));
            var first = Path.Combine(newChoices.FullName, "first.json");
            var second = Path.Combine(newChoices.FullName, "second.json");
            File.WriteAllText(Path.Combine(legacy, "settings.json"), """{"Theme":"dark"}""");
            File.WriteAllText(first, "current");
            File.WriteAllText(Path.Combine(oldChoices.FullName, "first.json"), "legacy");
            File.WriteAllText(Path.Combine(oldChoices.FullName, "second.json"), "legacy");

            DesktopPaths.ImportLegacyPreferences(directory.FullName);
            Assert.Equal("dark", new DesktopSettingsStore(Path.Combine(current, "settings.json")).Load().Theme);
            Assert.Equal("current", File.ReadAllText(first));
            Assert.Equal("legacy", File.ReadAllText(second));
            File.Delete(second);
            DesktopPaths.ImportLegacyPreferences(directory.FullName);
            Assert.False(File.Exists(second));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("CandidatesLabel")]
    [InlineData("Description")]
    [InlineData("StartRipLabel")]
    [InlineData("ScopeNotice")]
    [InlineData("LanguageLabel")]
    [InlineData("Status")]
    public void JapaneseAndEnglishResourcesExist(string key)
    {
        var en = UiStrings.Get(key, CultureInfo.GetCultureInfo("en"));
        var ja = UiStrings.Get(key, CultureInfo.GetCultureInfo("ja"));
        Assert.False(string.IsNullOrWhiteSpace(en));
        Assert.False(string.IsNullOrWhiteSpace(ja));
        Assert.NotEqual(en, ja);
    }

    [Fact]
    public void RippingRemainsDisabledAndLanguageChangeNotifies()
    {
        var vm = new MainWindowViewModel();
        var before = vm.CandidatesLabel;
        var notified = false;
        vm.PropertyChanged += (_, _) => notified = true;
        vm.ToggleLanguageCommand.Execute(null);
        Assert.True(notified);
        Assert.NotEqual(before, vm.CandidatesLabel);
        Assert.False(vm.CanRip);
    }

    [Fact]
    public void ExternalPacksSupportPartialTranslationsAndRegionalFallback()
    {
        var directory = Directory.CreateTempSubdirectory("cdinfoworks-language-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "fr.json"),
                """{"name":"Français","strings":{"SettingsLabel":"Paramètres","StartRipLabel":"Extraire","TagSelection":"Sur {1}, {0} sélectionnés"}}""");
            File.WriteAllText(Path.Combine(directory.FullName, "fr-CA.json"),
                """{"name":"Français (Canada)","strings":{"SettingsLabel":"Réglages"}}""", new System.Text.UTF8Encoding(true));
            var languages = LanguageCatalog.Load(directory.FullName);
            var french = languages.ResolveCulture("fr-CA", CultureInfo.GetCultureInfo("ja-JP"));
            Assert.Equal("fr-CA", french.Name);
            Assert.Equal("Français (Canada)", languages.Languages.Single(language => language.Code == "fr-CA").Name);
            Assert.Equal("Réglages", languages.Get("SettingsLabel", french));
            Assert.Equal("Extraire", languages.Get("StartRipLabel", french));
            Assert.Equal("Sur 3, 2 sélectionnés", languages.Format("TagSelection", french, 2, 3));
            Assert.Equal(UiStrings.Get("Description", CultureInfo.GetCultureInfo("en")), languages.Get("Description", french));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void BrokenTranslationFilesAndFormatItemsUseTheBuiltInText()
    {
        var directory = Directory.CreateTempSubdirectory("cdinfoworks-language-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "de.json"), """{"name":"Deutsch","strings":""");
            File.WriteAllText(Path.Combine(directory.FullName, "es.json"), """{"name":"\uD800","strings":{}}""");
            File.WriteAllText(Path.Combine(directory.FullName, "fr.json"),
                """{"name":"Français","strings":{"TagSelection":"{0:D999999999} de {1}","ProgressTrackNumber":"Piste {0:00}/{6:00}","MusicCenterRecycled":"{0} par {"}}""");
            File.WriteAllText(Path.Combine(directory.FullName, "ja.json"),
                """{"name":"日本語","strings":{"SettingsLabel":"設定のテスト"}}""");
            var languages = LanguageCatalog.Load(directory.FullName);
            Assert.Equal(new[] { "ja", "en", "fr" }, languages.Languages.Select(language => language.Code));
            var french = CultureInfo.GetCultureInfo("fr");
            Assert.Equal("2 of 3 files selected", languages.Format("TagSelection", french, 2, 3));
            Assert.Equal("Track 02/03", languages.Format("ProgressTrackNumber", french, 2, 3));
            Assert.Equal("Moved 2 original audio files to the Recycle Bin.", languages.Format("MusicCenterRecycled", french, 2));
            var japanese = languages.ResolveCulture("de", CultureInfo.GetCultureInfo("ja-JP"));
            Assert.Equal("ja", japanese.Name);
            Assert.Equal("設定のテスト", languages.Get("SettingsLabel", japanese));
            Assert.Equal(UiStrings.Get("Description", japanese), languages.Get("Description", japanese));
        }
        finally { directory.Delete(recursive: true); }
    }
}
