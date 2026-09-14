using LightTranslate.Core.Text;

namespace LightTranslate.Core.Translation;

public static class LatexResponsePolicy
{
    public static string Normalize(string? content) =>
        CodeFence.Strip(content?.Replace("\r\n", "\n"));

    public static bool IsUsable(string? normalized) =>
        !string.IsNullOrWhiteSpace(normalized);
}
