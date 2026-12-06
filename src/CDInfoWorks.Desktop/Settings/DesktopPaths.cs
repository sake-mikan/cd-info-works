namespace CDInfoWorks.Desktop.Settings;

internal static class DesktopPaths
{
    private const string LegacyFolder = "DiscStudio";
    private const string ProductFolder = "CDInfoWorks";
    internal static string UserRoot => Path.Combine(LocalAppData, ProductFolder);
    internal static string LegacyUserRoot => Path.Combine(LocalAppData, LegacyFolder);
    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    internal static string? EnvironmentValue(string name) =>
        Environment.GetEnvironmentVariable("CDINFOWORKS_" + name) ??
        Environment.GetEnvironmentVariable("DISCSTUDIO_" + name);

    internal static void ImportLegacyPreferences(string localAppData)
    {
        var source = Path.Combine(localAppData, LegacyFolder);
        var destination = Path.Combine(localAppData, ProductFolder);
        var marker = Path.Combine(destination, ".preferences-migrated");
        if (File.Exists(marker) || !Directory.Exists(source)) return;

        try
        {
            CopyMissing(Path.Combine(source, "settings.json"), Path.Combine(destination, "settings.json"));
            var choices = Path.Combine(source, "disc-choices");
            if (Directory.Exists(choices))
            {
                foreach (var file in Directory.EnumerateFiles(choices, "*.json"))
                    CopyMissing(file, Path.Combine(destination, "disc-choices", Path.GetFileName(file)));
            }
            Directory.CreateDirectory(destination);
            using var completed = new FileStream(marker, FileMode.OpenOrCreate, FileAccess.Write);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void CopyMissing(string source, string destination)
    {
        if (!File.Exists(source) || File.Exists(destination)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(source, temporary);
            File.Move(temporary, destination);
        }
        catch (IOException) when (File.Exists(destination)) { }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
