namespace LightTranslate.Core.Text;

public static class CodeFence
{
    // 模型经常无视“不要使用代码围栏”的要求，把整段回答包进 ```lang ... ```。
    // 只剥离最外层的一对围栏，内部内容原样保留。
    public static string Strip(string? content)
    {
        var trimmed = content?.Trim() ?? string.Empty;
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var firstNewLine = trimmed.IndexOf('\n');
        var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
        return firstNewLine >= 0 && lastFence > firstNewLine
            ? trimmed[(firstNewLine + 1)..lastFence].Trim()
            : trimmed;
    }
}
