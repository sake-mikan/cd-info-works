namespace CDInfoWorks.Infrastructure.Updates;

/// <summary>
/// Replaces the files of an installed copy with those of an extracted release ZIP.
/// Files the user added (FFmpeg in tools, extra languages, logs) are never touched. Every replaced or removed
/// file is first moved to a backup folder, so a failure restores the previous version.
/// </summary>
public static class UpdateInstaller
{
    /// <summary>Lists, one per line, the files a release ZIP installs. Written by the publish script.</summary>
    public const string ManifestName = "package-files.txt";
    private const string BackupFolder = ".update-backup";
    // The bundled .NET runtime belongs to the package: files from an older runtime are removed.
    private const string RuntimeFolder = "runtime";

    public static bool IsInstallation(string directory) =>
        File.Exists(Path.Combine(directory, AppUpdateClient.ExecutableName)) &&
        File.Exists(Path.Combine(directory, "CDInfoWorks.Desktop.dll"));

    /// <summary>True when files can be created in <paramref name="directory"/>.</summary>
    public static bool CanWrite(string directory)
    {
        var probe = Path.Combine(directory, $".write-test-{Guid.NewGuid():N}");
        try
        {
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static void Apply(string package, string target, Action<string>? log = null)
    {
        package = Path.GetFullPath(package);
        target = Path.GetFullPath(target);
        if (!IsInstallation(package) || !IsInstallation(target) ||
            string.Equals(package.TrimEnd('\\', '/'), target.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The update source or destination is not a CD Info Works folder.");

        var incoming = Directory.EnumerateFiles(package, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(package, path)).ToArray();
        var incomingSet = new HashSet<string>(incoming, StringComparer.OrdinalIgnoreCase);
        var obsolete = ObsoleteFiles(target, incomingSet).ToArray();

        var backup = Path.Combine(target, BackupFolder);
        AppUpdateClient.DeleteDirectory(backup);
        var moved = new List<string>();   // Relative paths moved into the backup.
        var written = new List<string>(); // Relative paths copied from the package.
        try
        {
            foreach (var relative in obsolete)
            {
                MoveToBackup(relative);
                log?.Invoke("removed " + relative);
            }
            foreach (var relative in incoming)
            {
                var destination = Path.Combine(target, relative);
                if (File.Exists(destination)) MoveToBackup(relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(Path.Combine(package, relative), destination);
                written.Add(relative);
            }
            log?.Invoke($"installed {written.Count} file(s)");
        }
        catch (Exception failure)
        {
            log?.Invoke("rolling back: " + failure.Message);
            foreach (var relative in Enumerable.Reverse(written))
                TryRun(() => File.Delete(Path.Combine(target, relative)), log);
            foreach (var relative in Enumerable.Reverse(moved))
                TryRun(() => File.Move(Path.Combine(backup, relative), Path.Combine(target, relative), overwrite: true), log);
            throw;
        }
        TryRun(() => AppUpdateClient.DeleteDirectory(backup), log);

        void MoveToBackup(string relative)
        {
            var saved = Path.Combine(backup, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
            File.Move(Path.Combine(target, relative), saved);
            moved.Add(relative);
        }
    }

    /// <summary>Package files from the installed version that the new version no longer ships.</summary>
    internal static IEnumerable<string> ObsoleteFiles(string target, IReadOnlySet<string> incoming)
    {
        var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var manifest = Path.Combine(target, ManifestName);
        if (File.Exists(manifest))
        {
            foreach (var line in File.ReadLines(manifest))
            {
                var relative = line.Trim().Replace('/', Path.DirectorySeparatorChar);
                if (relative.Length > 0 && IsInside(target, relative)) owned.Add(relative);
            }
        }
        var runtime = Path.Combine(target, RuntimeFolder);
        if (Directory.Exists(runtime))
        {
            foreach (var path in Directory.EnumerateFiles(runtime, "*", SearchOption.AllDirectories))
                owned.Add(Path.GetRelativePath(target, path));
        }
        return owned.Where(relative => !incoming.Contains(relative) && File.Exists(Path.Combine(target, relative)))
            .Order(StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsInside(string root, string relative)
    {
        if (Path.IsPathRooted(relative)) return false;
        var full = Path.GetFullPath(Path.Combine(root, relative));
        return full.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase) && !relative.Split(Path.DirectorySeparatorChar).Contains("..");
    }

    private static void TryRun(Action action, Action<string>? log)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Invoke("cleanup: " + ex.Message); }
    }
}
