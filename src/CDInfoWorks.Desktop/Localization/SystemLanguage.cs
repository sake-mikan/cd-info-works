using System.Globalization;
using System.Runtime.InteropServices;

namespace CDInfoWorks.Desktop.Localization;

/// <summary>The language the user chose for the system, used when no language is saved in Settings.</summary>
/// <remarks>
/// Windows and Linux (LANG / LC_ALL) give it to .NET as the UI culture. A macOS app started from the Finder has no LANG,
/// so its UI culture is invariant: there the first of the user's preferred languages comes from Core Foundation.
/// </remarks>
internal static class SystemLanguage
{
    internal static CultureInfo Current()
    {
        var culture = CultureInfo.CurrentUICulture;
        if (OperatingSystem.IsMacOS() && MacPreferredLanguage() is { } preferred) return preferred;
        return culture;
    }

    private static CultureInfo? MacPreferredLanguage()
    {
        try
        {
            var languages = CFLocaleCopyPreferredLanguages();
            if (languages == IntPtr.Zero) return null;
            try
            {
                if (CFArrayGetCount(languages) < 1) return null;
                var first = CFArrayGetValueAtIndex(languages, 0);
                var buffer = new byte[128];
                if (!CFStringGetCString(first, buffer, buffer.Length, 0x08000100)) return null; // kCFStringEncodingUTF8
                var code = System.Text.Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0) is var end and >= 0 ? end : buffer.Length);
                return Parse(code);
            }
            finally { CFRelease(languages); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    /// <summary>Apple codes such as "zh-Hans-CN" or "en-JP"; the script or region is dropped when .NET does not know the whole code.</summary>
    internal static CultureInfo? Parse(string code)
    {
        for (var candidate = code.Replace('_', '-'); candidate.Length >= 2; candidate = candidate[..Math.Max(0, candidate.LastIndexOf('-'))])
        {
            try
            {
                var culture = CultureInfo.GetCultureInfo(candidate, predefinedOnly: true);
                if (culture.Name.Length > 0) return culture;
            }
            catch (CultureNotFoundException) { }
            if (!candidate.Contains('-')) break;
        }
        return null;
    }

    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [DllImport(CoreFoundation)] private static extern IntPtr CFLocaleCopyPreferredLanguages();
    [DllImport(CoreFoundation)] private static extern nint CFArrayGetCount(IntPtr array);
    [DllImport(CoreFoundation)] private static extern IntPtr CFArrayGetValueAtIndex(IntPtr array, nint index);
    [DllImport(CoreFoundation)] [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CFStringGetCString(IntPtr text, byte[] buffer, nint size, uint encoding);
    [DllImport(CoreFoundation)] private static extern void CFRelease(IntPtr value);
}
