namespace LightTranslate.Core.Translation;

/// <summary>
/// 判断本机 OCR 文字在「同时有截图」时能不能当作原文送出去。有截图时截图
/// 才是真源，OCR 文字只有写成正常英文散文才值得一并送出。
/// </summary>
public static class LatexTextTrustPolicy
{
    // 少于这个长度的字母串不可能是英文单词。它会漏掉「识别错误恰好产出
    // 长度足够的字母串」的情况（例如 Gi 被认成 Gii），这是故意接受的：
    // 为那种情况加阈值去追，换来的是把真实散文误判成公式垃圾的风险，而
    // 误判的方向是不对称的——误判成散文只是退回今天的行为，误判成垃圾
    // 却会把真实原文丢掉。
    public const int MinimumProseWordLength = 3;

    /// <summary>
    /// 文字里含有长度足够的连续拉丁字母串，即像正常英文散文。
    /// </summary>
    public static bool ContainsProseWord(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var run = 0;
        foreach (var character in text)
        {
            if (IsAsciiLetter(character))
            {
                run++;
                if (run >= MinimumProseWordLength)
                {
                    return true;
                }
            }
            else
            {
                run = 0;
            }
        }

        return false;
    }

    private static bool IsAsciiLetter(char value) =>
        value is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
}
