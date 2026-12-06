using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CDInfoWorks.Platform.Windows;

[SupportedOSPlatform("windows")]
public static class WindowsSystemSounds
{
    public static void PlayCompleted() => PlaySoundW("SystemAsterisk", IntPtr.Zero, 0x00010003);

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySoundW(string alias, IntPtr module, uint flags);
}
