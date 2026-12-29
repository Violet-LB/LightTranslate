using System.Text;

namespace LightTranslate.Core.Documents;

/// <summary>
/// 文档上下文（文档标题 + 当前小节标题）的计算。
///
/// 逐块独立翻译会丢掉术语与语气的一致性：同一篇论文里 "loss" 在摘要、方法、
/// 实验三处可能被译成不同词。这里不增加请求次数、也不改并发，只给每个块算出
/// "翻译它时最近的一个 Title/Heading"：由 <c>DocumentBlockTranslator</c> 把它
/// 追加进 system prompt。
///
/// 规则：按阅读顺序（<see cref="DocumentBlock.ReadingOrder"/>）扫描；标题块自身
/// 用**前一个**标题作文档上下文（用自己当上下文没有信息量）；还没有任何标题时
/// 回退到 <see cref="DocumentLayout.Title"/>。全文既无标题也无文档标题时返回空
/// 字典——调用方据此不注入任何上下文。
/// </summary>
public static class DocumentSectionContextPolicy
{
    /// <summary>
    /// 注入 prompt 的上下文长度上限（字符）。标题被版面判定拉长（整段误判为
    /// Heading）时不至于把提示词撑大，也不至于按块重复烧 token。
    /// </summary>
    public const int MaxContextLength = 120;

    /// <summary>
    /// 计算每个块的上下文：block.Id → 最近的 Title/Heading 文本（必要时回退
    /// 文档标题）。空布局、无标题布局都安全，返回空字典。
    /// </summary>
    public static IReadOnlyDictionary<string, string> Build(DocumentLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var contexts = new Dictionary<string, string>(
            layout.Blocks.Count,
            StringComparer.Ordinal);
        if (layout.Blocks.Count == 0)
        {
            return contexts;
        }

        var current = NormalizeContextText(layout.Title);
        foreach (var block in layout.Blocks.OrderBy(block => block.ReadingOrder))
        {
            if (current.Length > 0)
            {
                contexts[block.Id] = current;
            }

            if (block.Kind is DocumentBlockKind.Title or DocumentBlockKind.Heading)
            {
                var heading = NormalizeContextText(block.Text);
                if (heading.Length > 0)
                {
                    current = heading;
                }
            }
        }

        return contexts;
    }

    /// <summary>
    /// 把标题文本整理成可以安全拼进 system prompt 的一行：折叠所有空白与控制
    /// 字符、去掉首尾空白、超长截断。文档标题/标题都来自文件内容，属于不可信
    /// 输入——不允许它换行伪造新的提示词段落。
    /// </summary>
    public static string NormalizeContextText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(text.Length, MaxContextLength));
        var pendingSpace = false;
        foreach (var value in text)
        {
            if (char.IsWhiteSpace(value) || char.IsControl(value))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(value);
        }

        if (builder.Length <= MaxContextLength)
        {
            return builder.ToString();
        }

        return string.Concat(
            builder.ToString(0, MaxContextLength - 1),
            "…");
    }
}
