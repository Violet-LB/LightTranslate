using LightTranslate.Infrastructure.Input;
using LightTranslate.Infrastructure.Interop;

namespace LightTranslate.Infrastructure.Tests.Input;

public sealed class LowLevelHookThreadTests
{
    [Fact]
    public void MouseHook_StartsOnDedicatedMessageThread()
    {
        var callerThread = NativeMethods.GetCurrentThreadId();
        using var hook = new LowLevelMouseHook();

        hook.Start();

        Assert.NotEqual(0u, hook.HookThreadId);
        Assert.NotEqual(callerThread, hook.HookThreadId);
    }

    [Fact]
    public void EscapeHook_StartsOnDedicatedMessageThread()
    {
        var callerThread = NativeMethods.GetCurrentThreadId();
        using var hook = new LowLevelEscapeHook();

        hook.Start();

        Assert.NotEqual(0u, hook.HookThreadId);
        Assert.NotEqual(callerThread, hook.HookThreadId);
    }
}
