using System.Runtime.InteropServices;
using LightTranslate.Infrastructure.Interop;

namespace LightTranslate.Infrastructure.Tests.Input;

public sealed class NativeInputLayoutTests
{
    [Fact]
    public void Input_MatchesWindowsNativeStructureSize()
    {
        var expectedSize = IntPtr.Size == 8 ? 40 : 28;

        Assert.Equal(
            expectedSize,
            Marshal.SizeOf<NativeMethods.Input>());
    }
}
