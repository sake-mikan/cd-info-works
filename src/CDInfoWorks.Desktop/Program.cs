using Avalonia;
using Avalonia.Media;
using CDInfoWorks.Desktop.Localization;
using CDInfoWorks.Desktop.Updates;

namespace CDInfoWorks.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args) => args is [UpdateApplier.ApplyArgument, var processId, var target]
        ? UpdateApplier.Run(processId, target)
        : BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace()
            .With(new FontManagerOptions { FontFallbacks = UiFonts.Fallbacks });
}
