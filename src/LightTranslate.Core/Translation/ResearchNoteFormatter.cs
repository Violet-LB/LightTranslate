using System.Text;

namespace LightTranslate.Core.Translation;

public static class ResearchNoteFormatter
{
    public static string Format(
        string source,
        string translation,
        string latex,
        bool isOcr = false,
        bool isIncomplete = false,
        bool mathNeedsReview = false)
    {
        var note = new StringBuilder("# 论文阅读摘录\n\n");
        if (!string.IsNullOrWhiteSpace(source))
        {
            note.Append(isOcr ? "## 原文（OCR，需核对）\n\n" : "## 原文\n\n")
                .Append(Normalize(source)).Append("\n\n");
        }
        if (!string.IsNullOrWhiteSpace(translation))
        {
            note.Append(isIncomplete ? "## 译文（未完成）\n\n" : "## 译文\n\n")
                .Append(Normalize(translation)).Append("\n\n");
        }
        if (!string.IsNullOrWhiteSpace(latex))
        {
            note.Append("## 公式与排版\n\n")
                .Append(Normalize(latex)).Append("\n\n");
        }
        note.Append("> 来源：请补充论文标题、页码或链接。\n");
        if (isIncomplete)
        {
            note.Append("> 译文未完整生成，请对照原文补全。\n");
        }
        if (!string.IsNullOrWhiteSpace(latex))
        {
            note.Append("> 公式为模型转换结果，请核对上下标、符号及无法辨认标记。\n");
        }
        if (mathNeedsReview)
        {
            note.Append("> 译文中有公式未能可靠排版或原文结构缺失，请对照论文核对。\n");
        }
        return note.ToString().TrimEnd();
    }

    private static string Normalize(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();
}
