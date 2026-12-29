using System.Text;
using System.Text.RegularExpressions;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Reading;

/// <summary>只接受能在实际图像上定位的文字。Box 是原图中的归一化坐标，原点在左上角。</summary>
public sealed record DiagramLabel(int Id, string Text, ScreenRect Box, bool FromOcr = false)
{
    public static DiagramLabel[] FromPage(PdfTextLayer layer, ScreenRect region)
    {
        if (region.IsEmpty) return [];
        var labels = new List<DiagramLabel>();
        foreach (var row in layer.Rows.Where(l => region.IntersectsWith(l.Bounds)))
        {
            var name = new StringBuilder();
            ScreenRect box = default;
            void Flush()
            {
                var text = name.ToString().Trim();
                if (!box.IsEmpty && text.Length is >= 2 and <= 88 && text.Any(char.IsLetter))
                {
                    var area = ScreenRect.FromBounds(
                        Math.Clamp((box.Left - region.Left) / region.Width, 0, 1),
                        Math.Clamp((box.Top - region.Top) / region.Height, 0, 1),
                        Math.Clamp((box.Right - region.Left) / region.Width, 0, 1),
                        Math.Clamp((box.Bottom - region.Top) / region.Height, 0, 1));
                    if (!area.IsEmpty && !labels.Any(l => l.Text == text && l.Box.OverlapRatio(area) > .75))
                        labels.Add(new(0, text, area));
                }
                box = default;
                name.Clear();
            }

            foreach (var glyph in row.Glyphs)
            {
                var g = glyph.Bounds;
                if (g.CenterX < region.Left || g.CenterX > region.Right ||
                    g.CenterY < region.Top || g.CenterY > region.Bottom) continue;
                var gap = g.Left - box.Right;
                // 同一条基线上的相邻节点不能拼成一句。叠印的旧图层也单独处理。
                if (!box.IsEmpty && (gap > Math.Max(2.5, Math.Max(g.Height, box.Height) * .87) ||
                    glyph.WordStart && gap < -Math.Max(1.5, g.Height * .45))) Flush();
                if (!box.IsEmpty && (glyph.SpaceBefore || gap > Math.Max(.9, g.Height * .25))) name.Append(' ');
                name.Append(glyph.Text);
                box = box.IsEmpty ? g : box.Union(g);
            }
            Flush();
            if (labels.Count >= 180) break;
        }
        return Renumber(labels);
    }

    public static DiagramLabel[] Renumber(IEnumerable<DiagramLabel> labels) => labels
        .Where(l => l.Text.Length is > 0 and <= 88 && !l.Box.IsEmpty && new ScreenRect(0, 0, 1, 1).Contains(l.Box, 0))
        .OrderBy(l => Math.Round(l.Box.CenterY * 100)).ThenBy(l => l.Box.Left)
        .Take(160).Select((label, i) => label with { Id = i + 1 }).ToArray();

    // 通用术语与论文证据分开呈现，不能据此推断作者采用了某种具体实现。
    public string Gloss()
    {
        var value = Text.ToLowerInvariant().Replace('-', ' ').Trim();
        if (value.Contains("cross attention")) return "用一组表示去查询另一组表示。先核对哪一路提供查询，哪一路提供键和值。";
        if (value.Contains("self attention")) return "同一组输入内部按相关性聚合信息。看每个位置允许关注哪些位置。";
        if (value.Contains("attention")) return "按相关性分配权重并聚合信息。顺着连线找查询、键和值分别来自哪里。";
        if (value.Contains("encoder")) return "把原始输入变成便于后续计算的表示。看它保留的是逐位置特征还是整体向量。";
        if (value.Contains("decoder")) return "从中间表示产生所需输出。注意区分一次预测和逐步生成。";
        if (value.Contains("embedding")) return "把离散对象映射到向量。先找清一个向量对应一个词、一块图像还是一个样本。";
        if (value.Contains("residual") || value.Contains("shortcut")) return "保留一条跳过部分运算的路径。检查两路在何处、用什么方式合并。";
        if (value.Contains("concat")) return "沿一个维度拼接特征，其他维度需兼容。与逐元素相加不同。";
        if (value.Contains("pooling")) return "把一组局部特征汇总成更少的表示。查看汇总维度和可能丢失的细节。";
        if (value.Contains("softmax")) return "沿指定维度把分数转成总和为一的权重。先确认归一化的是类别还是位置。";
        if (value.Contains("contrastive")) return "利用样本之间的对应关系学习表示。核对正样本和负样本分别怎样构造。";
        if (value.Contains("loss")) return "训练时衡量预测与目标之间的差异。看它约束哪部分参数，推理时是否还需要。";
        if (value.Contains("retriev")) return "从候选集合中挑出相关项。先找查询、候选库、相似度和保留数量。";
        if (value.Contains("baseline")) return "用于比较的参照方法或条件。核对比较时其他设置是否一致。";
        if (value.Contains("inference")) return "模型应用到新输入的阶段。重点检查是否需要额外模型、检索库或标签。";
        if (value.Contains("system prompt")) return "放在任务输入之前的指令或角色设定。注意区分修改输入和更新模型参数。";
        return "";
    }

    private static readonly Regex Words = new(@"[a-zA-Z][a-zA-Z0-9]*|[\u4e00-\u9fff]{2,}",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly HashSet<string> Common = new(
        "the and for with was were from their this that here into than has have are should can must its our them data using new you what how which such also model models step first second then".Split(' '),
        StringComparer.OrdinalIgnoreCase);

    internal static string[] Terms(string text) => Words.Matches(text)
        .Select(m => m.Value).Where(t => t.Length > 1 && !Common.Contains(t) &&
            (t.Length >= 4 || t.All(char.IsUpper) || t[0] >= '\u4e00')).Distinct(StringComparer.OrdinalIgnoreCase).Take(40).ToArray();

    internal static int Score(string text, string[] keys)
    {
        var hits = 0;
        foreach (var key in keys)
        {
            var index = 0;
            while ((index = text.IndexOf(key, index, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                var end = index + key.Length;
                if (key[0] >= '\u4e00' || (index == 0 || !char.IsAsciiLetterOrDigit(text[index - 1])) &&
                    (end == text.Length || !char.IsAsciiLetterOrDigit(text[end])))
                {
                    hits++;
                    break;
                }
                index = end;
            }
        }
        return hits;
    }
}
