using System.Runtime.CompilerServices;
using CDInfoWorks.Infrastructure.Exporting;

namespace CDInfoWorks.Tests;

public sealed class InstallerScriptTests
{
    [Fact]
    public void SetupDownloadsTheSameFfmpegAsTheApp()
    {
        var script = File.ReadAllText(Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "installer", "CDInfoWorks.iss"));
        Assert.Contains($"#define FfmpegBuild \"{FfmpegSetup.Build}\"", script, StringComparison.Ordinal);
        Assert.Contains($"#define FfmpegHash \"{FfmpegSetup.ArchiveHash}\"", script, StringComparison.Ordinal);
        Assert.Contains($"#define FfmpegUrl \"{FfmpegSetup.PackageUrl.Replace(FfmpegSetup.Build + ".zip", "", StringComparison.Ordinal)}\" + FfmpegBuild + \".zip\"",
            script, StringComparison.Ordinal);
        var version = FfmpegSetup.Version.Split(' ')[0];
        Assert.Contains($"ja.FfmpegTask=FFmpeg {version} ", script, StringComparison.Ordinal);
        Assert.Contains($"en.FfmpegTask=Download and install FFmpeg {version} ", script, StringComparison.Ordinal);
    }

    private static string Here([CallerFilePath] string path = "") => path;
}
