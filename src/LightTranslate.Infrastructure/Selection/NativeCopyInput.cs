using System.Runtime.InteropServices;
using LightTranslate.Infrastructure.Interop;

namespace LightTranslate.Infrastructure.Selection;

internal static class NativeCopyInput
{
    internal static bool TrySend(out string? failureReason)
    {
        var pressedModifier = GetPressedModifier();
        if (pressedModifier is not null)
        {
            failureReason = $"modifier_pressed:{pressedModifier}";
            return false;
        }

        var inputs = new[]
        {
            Create(NativeMethods.VkControl, keyUp: false),
            Create(NativeMethods.VkC, keyUp: false),
            Create(NativeMethods.VkC, keyUp: true),
            Create(NativeMethods.VkControl, keyUp: true)
        };

        var sent = NativeMethods.SendInput(
            (uint)inputs.Length,
            inputs,
            Marshal.SizeOf<NativeMethods.Input>());

        if (sent == inputs.Length)
        {
            failureReason = null;
            return true;
        }

        failureReason =
            $"send_input_failed:{Marshal.GetLastWin32Error()}:{sent}/{inputs.Length}";
        var recovery = new[]
        {
            Create(NativeMethods.VkC, keyUp: true),
            Create(NativeMethods.VkControl, keyUp: true)
        };
        NativeMethods.SendInput(
            (uint)recovery.Length,
            recovery,
            Marshal.SizeOf<NativeMethods.Input>());
        return false;
    }

    internal static string? GetPressedModifier()
    {
        if (IsPressed(NativeMethods.VkControl))
        {
            return "control";
        }

        if (IsPressed(NativeMethods.VkShift))
        {
            return "shift";
        }

        if (IsPressed(NativeMethods.VkMenu))
        {
            return "alt";
        }

        if (IsPressed(NativeMethods.VkLWin))
        {
            return "left_windows";
        }

        return IsPressed(NativeMethods.VkRWin)
            ? "right_windows"
            : null;
    }

    private static bool IsPressed(int virtualKey) =>
        (NativeMethods.GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    private static NativeMethods.Input Create(int virtualKey, bool keyUp) =>
        new()
        {
            Type = NativeMethods.InputKeyboard,
            Data = new NativeMethods.InputUnion
            {
                Keyboard = new NativeMethods.KeyboardInput
                {
                    VirtualKey = (ushort)virtualKey,
                    Flags = keyUp ? NativeMethods.KeyEventKeyUp : 0
                }
            }
        };
}
