namespace LightTranslate.Infrastructure.Documents;

/// <summary>
/// PDF 文本层探测：判断一页是否存在"可用文字"，决定是否走 OCR 兜底。
///
/// 判据不能只看字符数：嵌入子集字体缺少 ToUnicode 映射时，PdfPig 会把字符解析成
/// <c>(cid:NNN)</c> 或 U+FFFD，页面上"有字"但既不可搜索也不可翻译，这类页面同样
/// 需要 OCR 兜底，因此"已映射字符数"是独立门槛。
/// </summary>
public static class PdfTextLayerProbe
{
    /// <summary>一页至少要有这么多个字符，才认为存在文本层。</summary>
    public const int MinLettersPerPage = 20;

    /// <summary>一页至少要有这么多个"已映射字符"（非 CID 乱码），才认为文本层可用。</summary>
    public const int MinMappedLettersPerPage = 20;

    /// <summary>
    /// 文本层是否可用。两个门槛都要过：字符总数与已映射字符数。
    /// </summary>
    /// <param name="letterCount">该页 PdfPig 解析出的字符数。</param>
    /// <param name="mappedLetterCount">
    /// 其中能映射到 Unicode 的字符数，见 <see cref="CountMappedLetters"/>。
    /// </param>
    public static bool HasUsableTextLayer(int letterCount, int mappedLetterCount) =>
        letterCount >= MinLettersPerPage &&
        mappedLetterCount >= MinMappedLettersPerPage;

    /// <summary>
    /// 统计已映射字符数：空白不计，CID 乱码与替换字符整段不计。
    /// </summary>
    public static int CountMappedLetters(IEnumerable<string?> letters)
    {
        ArgumentNullException.ThrowIfNull(letters);

        var count = 0;
        foreach (var value in letters)
        {
            if (string.IsNullOrEmpty(value) || IsUnresolvedCid(value))
            {
                continue;
            }

            foreach (var character in value)
            {
                if (!char.IsWhiteSpace(character))
                {
                    count++;
                }
            }
        }

        return count;
    }

    /// <summary>
    /// 是否是未解析的 CID：PdfPig 用 <c>(cid:12)</c> 表示缺失 ToUnicode 映射的字符，
    /// 无法映射时退化为替换字符 U+FFFD。
    /// </summary>
    public static bool IsUnresolvedCid(string? text) =>
        !string.IsNullOrEmpty(text) &&
        (text.Contains("(cid:", StringComparison.Ordinal) ||
         text.Contains('\uFFFD'));
}
