namespace LightTranslate.Core.Input;

public static class HotkeyGestureParser
{
    public static bool TryParse(
        string? text,
        out HotkeyGesture? gesture)
    {
        gesture = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var token = text.Trim();
        if (token.Contains('+'))
        {
            return false;
        }

        if (!TryParseKey(
                token,
                out var virtualKey,
                out var displayKey))
        {
            return false;
        }

        gesture = new HotkeyGesture(
            HotkeyModifiers.NoRepeat,
            virtualKey,
            displayKey);
        return true;
    }

    private static bool TryParseKey(
        string token,
        out uint virtualKey,
        out string display)
    {
        virtualKey = 0;
        display = string.Empty;
        if (token.Length is 2 or 3 &&
            token[0] is 'F' or 'f' &&
            int.TryParse(
                token.AsSpan(1),
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var functionKey) &&
            functionKey is >= 1 and <= 11)
        {
            virtualKey = (uint)(0x70 + functionKey - 1);
            display = $"F{functionKey}";
            return true;
        }

        return false;
    }
}
