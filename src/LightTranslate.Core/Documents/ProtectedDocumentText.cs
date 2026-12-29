using System.Globalization;
using System.Text;
using LightTranslate.Core.Text;

namespace LightTranslate.Core.Documents;

/// <summary>
/// 将已识别的行内数学与代码作为不可改写片段保留。先保护后分段，确保切分不会截断公式。
/// </summary>
public sealed class ProtectedDocumentText
{
    public const string Instruction =
        "\n双中括号中的 QY 编号是原文里的公式或行内代码，按原顺序原样复制每个标记一次。" +
        "不要加引号、反引号、数学分隔符或补写其内容。";
    private readonly List<string> _fragments = [];
    private readonly string _prefix;

    private ProtectedDocumentText(string original)
    {
        _prefix = "[[QY";
        for (var i = 1; original.Contains(_prefix, StringComparison.Ordinal); i++)
            _prefix = "[[QY" + i.ToString(CultureInfo.InvariantCulture) + "_";
        var result = new StringBuilder();
        foreach (var part in MathTextParser.Parse(original))
        {
            if (part.Kind != MathTextKind.Text)
            {
                AppendProtected(result, part.Source);
                continue;
            }
            var text = part.Source;
            var start = 0;
            while (text.IndexOf('`', start) is var open && open >= 0)
            {
                var end = open + 1;
                while (end < text.Length && text[end] == '`') end++;
                var fence = text[open..end];
                var close = text.IndexOf(fence, end, StringComparison.Ordinal);
                if (close < 0) break;
                result.Append(text, start, open - start);
                start = close + fence.Length;
                AppendProtected(result, text[open..start]);
            }
            result.Append(text.AsSpan(start));
        }
        Value = result.ToString();
    }

    public string Value { get; }
    public bool IsProtected => _fragments.Count > 0;

    public static ProtectedDocumentText Prepare(string text) => new(text);

    private string Marker(int i) => _prefix + i.ToString(CultureInfo.InvariantCulture) + "]]";

    private void AppendProtected(StringBuilder output, string original)
    {
        output.Append(Marker(_fragments.Count));
        _fragments.Add(original);
    }

    public bool TryRestore(string translated, out string restored)
    {
        restored = translated;
        if (!IsProtected) return true;
        var builder = new StringBuilder();
        var start = 0;
        for (var i = 0; i < _fragments.Count; i++)
        {
            var at = translated.IndexOf(_prefix, start, StringComparison.Ordinal);
            var marker = Marker(i);
            if (at < 0 || !translated.AsSpan(at).StartsWith(marker, StringComparison.Ordinal))
                return false;
            builder.Append(translated, start, at - start);
            builder.Append(_fragments[i]);
            start = at + marker.Length;
        }
        if (translated.IndexOf(_prefix, start, StringComparison.Ordinal) >= 0) return false;
        builder.Append(translated.AsSpan(start));
        restored = builder.ToString();
        return true;
    }
}
