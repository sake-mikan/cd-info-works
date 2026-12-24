using System.Diagnostics;
using CDInfoWorks.Desktop.Settings;
using CDInfoWorks.Infrastructure.Updates;

namespace CDInfoWorks.Desktop.Updates;

/// <summary>
/// Runs in the extracted new version, without any window: waits for the old app to exit,
/// replaces its files and starts it again.
/// </summary>
internal static class UpdateApplier
{
    internal const string ApplyArgument = "--apply-update";
    internal const string UpdatedArgument = "--updated";
    internal const string FailedArgument = "--update-failed";
    internal static string WorkDirectory => Path.Combine(DesktopPaths.UserRoot, "updates");
    internal static string LogPath => Path.Combine(WorkDirectory, "update.log");

    internal static int Run(string processId, string target)
    {
        var package = AppContext.BaseDirectory;
        Log($"applying {package} to {target}");
        if (int.TryParse(processId, out var id)) WaitForExit(id);
        var installed = false;
        for (var attempt = 1; attempt <= 5 && !installed; attempt++)
        {
            try
            {
                UpdateInstaller.Apply(package, target, Log);
                installed = true;
            }
            // A file can stay locked for a moment after the old process exits, for example by antivirus software.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 5)
            {
                Log($"attempt {attempt} failed: {ex.Message}");
                Thread.Sleep(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex)
            {
                Log("failed: " + ex.Message);
                break;
            }
        }
        Log(installed ? "completed" : "kept the previous version");
        Start(target, installed ? UpdatedArgument : FailedArgument);
        return installed ? 0 : 1;
    }

    /// <summary>The setup installed this copy (its uninstaller sits beside the app), so updates go through the next setup.</summary>
    internal static bool InstalledBySetup => OperatingSystem.IsWindows() && File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    /// <summary>
    /// Runs the downloaded setup without its wizard. It waits for this app to close, keeps the install folder and
    /// settings, and starts the new version with <see cref="UpdatedArgument"/>.
    /// </summary>
    internal static void StartSetup(string setup)
    {
        var start = new ProcessStartInfo(setup) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(setup)! };
        foreach (var argument in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/UPDATE=1", "/LOG=" + Path.Combine(WorkDirectory, "setup.log") })
            start.ArgumentList.Add(argument);
        Log("running " + Path.GetFileName(setup));
        using var process = Process.Start(start) ?? throw new IOException("The setup did not start.");
    }

    /// <summary>Starts the extracted new version, which updates <paramref name="target"/> after this process exits.</summary>
    internal static void StartUpdater(string package, string target)
    {
        var start = new ProcessStartInfo(Path.Combine(package, AppUpdateClient.ExecutableName))
            { UseShellExecute = false, WorkingDirectory = package };
        start.ArgumentList.Add(ApplyArgument);
        start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add(Path.TrimEndingDirectorySeparator(target));
        using var process = Process.Start(start) ?? throw new IOException("The updater did not start.");
    }

    /// <summary>Removes downloaded updates once the updater has finished. The log is kept.</summary>
    internal static async Task CleanUpAsync(CancellationToken token)
    {
        var root = WorkDirectory;
        if (!Directory.Exists(root) || IsInside(AppContext.BaseDirectory, root)) return;
        await Task.Delay(TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool IsInside(string path, string root) =>
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static void WaitForExit(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            if (!process.WaitForExit(TimeSpan.FromMinutes(1))) Log("the previous app is still running");
        }
        catch (ArgumentException) { } // Already exited.
    }

    private static void Start(string target, string argument)
    {
        try
        {
            var start = new ProcessStartInfo(Path.Combine(target, AppUpdateClient.ExecutableName))
                { UseShellExecute = false, WorkingDirectory = target };
            start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        { Log("could not restart: " + ex.Message); }
    }

    private static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(WorkDirectory);
            File.AppendAllText(LogPath, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
