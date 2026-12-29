namespace LightTranslate.Core.Input;

/// <summary>
/// 快捷键文本的解析与格式化。
///
/// 两个入口的语法是**刻意收窄**的，宽语法会把用户的日常输入吃掉：
/// - <see cref="TryParse"/>：既有功能键写法，只接受单个 F1–F11（OCR 与中译英在用，行为不变）。
/// - <see cref="TryParseDocumentHotkey"/>：文档对照翻译专用，只接受
///   <c>Ctrl+Alt+&lt;单个字母或数字&gt;</c>（可再叠加 Shift）。三键组合不与打字冲突，
///   也不会遮蔽常见应用快捷键；默认值即 <c>Ctrl+Alt+D</c>。
///
/// 裸字母、裸数字、缺少 Ctrl 或 Alt、F 系列组合键一律拒绝。
/// </summary>
public static class HotkeyGestureParser
{
    private const uint NoRepeatFlag = 0x4000;

    private const int MinFunctionKey = 1;
    private const int MaxFunctionKey = 11;

    public static bool TryParse(
        string? text,
        out HotkeyGesture? gesture) =>
        TryParseFunctionKey(text, out gesture);

    /// <summary>
    /// 文档对照翻译的快捷键：<c>Ctrl+Alt+字母/数字</c>（可叠加 Shift），如 <c>Ctrl+Alt+D</c>。
    /// </summary>
    public static bool TryParseDocumentHotkey(
        string? text,
        out HotkeyGesture? gesture) =>
        TryParseDocumentCombination(text, out gesture);

    /// <summary>把已注册的手势转回规范文本，用于设置页回显与冲突比较。</summary>
    public static string Format(HotkeyGesture gesture)
    {
        ArgumentNullException.ThrowIfNull(gesture);
        var modifiers = gesture.Modifiers & ~HotkeyModifiers.NoRepeat;
        return modifiers == HotkeyModifiers.None
            ? gesture.DisplayText
            : $"{FormatModifiers(modifiers)}+{gesture.DisplayText}";
    }

    /// <summary>
    /// 两个手势是否等价（用于"各项快捷键不能重复"的校验）。
    /// 比较虚拟键 + 去掉 NoRepeat 的修饰键，与文本写法无关。
    /// </summary>
    public static bool AreEquivalent(
        HotkeyGesture? first,
        HotkeyGesture? second)
    {
        if (first is null || second is null)
        {
            return false;
        }

        return first.VirtualKey == second.VirtualKey &&
               (first.Modifiers & ~HotkeyModifiers.NoRepeat) ==
               (second.Modifiers & ~HotkeyModifiers.NoRepeat);
    }

    /// <summary>把手势归一化成可比较的键：同一按键的不同写法得到同一个字符串。</summary>
    public static string Normalize(string? text) =>
        TryParseDocumentHotkey(text, out var documentGesture) &&
        documentGesture is not null
            ? $"{documentGesture.Modifiers & ~HotkeyModifiers.NoRepeat}|{documentGesture.VirtualKey}"
            : TryParse(text, out var gesture) && gesture is not null
                ? $"{gesture.Modifiers & ~HotkeyModifiers.NoRepeat}|{gesture.VirtualKey}"
                : string.Empty;

    private static bool TryParseFunctionKey(
        string? text,
        out HotkeyGesture? gesture)
    {
        gesture = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var token = text.Trim();
        if (token.Contains('+') ||
            !TryParseFunctionKeyToken(token, out var virtualKey, out var display))
        {
            return false;
        }

        gesture = new HotkeyGesture(
            HotkeyModifiers.NoRepeat,
            virtualKey,
            display);
        return true;
    }

    private static bool TryParseDocumentCombination(
        string? text,
        out HotkeyGesture? gesture)
    {
        gesture = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var rawParts = text.Split('+');
        var parts = rawParts
            .Select(part => part.Trim())
            .ToArray();
        if (parts.Length != 3 && parts.Length != 4)
        {
            return false;
        }

        if (parts.Any(part => part.Length == 0))
        {
            return false;
        }

        var modifiers = HotkeyModifiers.None;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            var modifier = ParseModifier(parts[i]);
            if (modifier == HotkeyModifiers.None ||
                modifiers.HasFlag(modifier))
            {
                return false;
            }

            modifiers |= modifier;
        }

        if (!modifiers.HasFlag(HotkeyModifiers.Control) ||
            !modifiers.HasFlag(HotkeyModifiers.Alt))
        {
            return false;
        }

        var keyToken = parts[^1];
        if (keyToken.Length != 1)
        {
            return false;
        }

        var upper = char.ToUpperInvariant(keyToken[0]);
        if (upper is not ((>= 'A' and <= 'Z') or (>= '0' and <= '9')))
        {
            return false;
        }

        gesture = new HotkeyGesture(
            modifiers | HotkeyModifiers.NoRepeat,
            upper,
            // DisplayText 只放主键名，修饰键由 Format 统一拼接，避免重复前缀。
            upper.ToString());
        return true;
    }

    private static HotkeyModifiers ParseModifier(string token) =>
        token.ToLowerInvariant() switch
        {
            "ctrl" or "control" => HotkeyModifiers.Control,
            "alt" => HotkeyModifiers.Alt,
            "shift" => HotkeyModifiers.Shift,
            _ => HotkeyModifiers.None
        };

    private static string FormatModifiers(HotkeyModifiers modifiers)
    {
        var parts = new List<string>(3);
        if (modifiers.HasFlag(HotkeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (modifiers.HasFlag(HotkeyModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (modifiers.HasFlag(HotkeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        return string.Join('+', parts);
    }

    private static bool TryParseFunctionKeyToken(
        string token,
        out uint virtualKey,
        out string display)
    {
        virtualKey = 0;
        display = string.Empty;
        if (token.Length is not (2 or 3) ||
            token[0] is not ('F' or 'f') ||
            !int.TryParse(
                token.AsSpan(1),
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var functionKey) ||
            functionKey is < MinFunctionKey or > MaxFunctionKey)
        {
            return false;
        }

        virtualKey = (uint)(0x70 + functionKey - 1);
        display = $"F{functionKey}";
        return true;
    }
}
