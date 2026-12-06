using CDInfoWorks.Platform.Windows.Discs;

namespace CDInfoWorks.Tests;

public sealed class C2AreaTests
{
    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void OnlyPointerBitsMarkASectorAsSuspect()
    {
        var area = new byte[296];
        Assert.False(WindowsCdAudioSource.HasC2Error(area));
        // HL-DT-ST GP68N on a clean disc: every pointer bit clear, 0x20 in the last byte.
        area[295] = 0x20;
        Assert.False(WindowsCdAudioSource.HasC2Error(area));
        area[294] = 0xFF;
        Assert.False(WindowsCdAudioSource.HasC2Error(area));
        area[293] = 0x01;
        Assert.True(WindowsCdAudioSource.HasC2Error(area));
        Array.Clear(area);
        area[0] = 0x80;
        Assert.True(WindowsCdAudioSource.HasC2Error(area));
    }
}
