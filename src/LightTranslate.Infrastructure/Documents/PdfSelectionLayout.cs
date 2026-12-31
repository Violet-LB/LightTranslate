using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;

namespace LightTranslate.Infrastructure.Documents;

// 只修正当前页的取字范围，不改变文献库中的段落、原图和批注坐标。
internal static class PdfSelectionLayout
{
    // 图中标签有时用位置略偏移的同一行字叠印出阴影。若照单全收，字序会向左跳回，
    // 复制时就出现两次标签。只合并上一完整词的逐字重印，保留相邻重复词、上下标和省略号。
    internal static bool IsOverprint(IReadOnlyList<PdfGlyph> line, IReadOnlyList<PdfGlyph> word)
    {
        var start = line.Count - word.Count;
        if (word.Count == 0 || start < 0 || !line[start].WordStart) return false;
        var hasText = false;
        for (var i = 0; i < word.Count; i++)
        {
            var old = line[start + i];
            var current = word[i];
            if (old.Text != current.Text || i > 0 && old.WordStart) return false;
            var a = old.Bounds;
            var b = current.Bounds;
            var dx = Math.Min(.48, .20 * Math.Min(a.Width, b.Width));
            var dy = Math.Min(1.15, .30 * Math.Min(a.Height, b.Height));
            if (Math.Abs(a.Left - b.Left) > dx || Math.Abs(a.Right - b.Right) > dx ||
                Math.Abs(a.Top - b.Top) > dy || Math.Abs(a.Bottom - b.Bottom) > dy) return false;
            hasText |= current.Text.Any(char.IsLetterOrDigit);
        }
        return hasText;
    }

    internal static void KeepCaptionsTogether(List<PdfLine> rows, double width, IEnumerable<ScreenRect> captions)
    {
        foreach (var box in captions)
        {
            if (box.Left >= width * .45 || box.Right <= width * .55) continue;
            // 通栏图注的末行往往比一栏还短。只有本块确实存在通栏行，才收回这样的短行。
            var members = Enumerable.Range(0, rows.Count).Where(i => Inside(rows[i].Bounds, box)).ToArray();
            var wide = Array.FindIndex(members, i => rows[i].Column == -1);
            if (wide < 0) continue;
            var paragraph = rows[members[wide]].Paragraph;
            foreach (var i in members)
                rows[i] = rows[i] with { Column = -1, Paragraph = paragraph };
        }
    }

    // 并排的示例框有时被当作通栏正文。要求多行长句在中线附近留出明显的空白，
    // 避免把居中标题、图例和多段缩进误判为栏缝。
    internal static bool SeparatePairedText(List<PdfLine> rows, double width)
    {
        if (width < 240 || rows.Any(l => l.Column != 0)) return false;
        var center = width / 2;
        var padding = width * .018;
        bool Clear(PdfLine line) => !line.Glyphs.Any(g => g.Bounds.Right > center - padding &&
            g.Bounds.Left < center + padding);
        bool Substantial(PdfLine line)
        {
            if (line.Bounds.Width < width * .45 || !Clear(line)) return false;
            return Enough(line.Glyphs.Where(g => g.Bounds.CenterX < center)) &&
                Enough(line.Glyphs.Where(g => g.Bounds.CenterX > center));

            bool Enough(IEnumerable<PdfGlyph> part) =>
                part.Count(g => g.WordStart) >= 4 && part.Count(g => char.IsLetter(g.Text, 0)) >= 12;
        }
        if (rows.Count(Substantial) < 5) return false;
        for (var i = rows.Count - 1; i >= 0; i--)
        {
            var line = rows[i];
            if (line.Bounds.Right <= center) continue;
            if (line.Bounds.Left >= center) rows[i] = line with { Column = 1 };
            else if (Clear(line)) Split(rows, i, [center], 0);
            else rows[i] = line with { Column = -1 };
        }
        return true;
    }

    // 长文本表格内按重复对齐的单元格起点分栏。数值表保留整行复制方式。
    internal static void SeparateTableCells(List<PdfLine> rows, IEnumerable<ScreenRect> tables)
    {
        var nextColumn = 2;
        foreach (var table in tables)
        {
            var indices = Enumerable.Range(0, rows.Count)
                .Where(i => rows[i].Column < 2 && Inside(rows[i].Bounds, table)).ToArray();
            if (indices.Length < 3) continue;
            var lines = indices.Select(i => rows[i]).ToArray();
            if (lines.Count(l => l.Glyphs.Count(g => char.IsLetter(g.Text, 0)) >= 16) < 2) continue;
            var cuts = CellBoundaries(lines);
            if (cuts.Count == 0 || !HasParallelProse(lines, cuts)) continue;
            for (var i = indices.Length - 1; i >= 0; i--) Split(rows, indices[i], cuts, nextColumn);
            nextColumn += cuts.Count + 1;
        }
    }

    // 有些图例和带模型名的数值表也存在稳定列线。须至少有相邻两行、每行两格有连续文字。
    private static bool HasParallelProse(PdfLine[] lines, List<double> cuts)
    {
        static bool Prose(IEnumerable<PdfGlyph> cell)
        {
            var letters = 0;
            var digits = 0;
            foreach (var glyph in cell)
            {
                if (char.IsLetter(glyph.Text, 0)) letters++;
                if (char.IsDigit(glyph.Text, 0)) digits++;
            }
            return letters >= 10 && letters > 3 * digits;
        }
        ScreenRect? previous = null;
        foreach (var line in lines.OrderBy(l => l.Bounds.CenterY))
        {
            var parts = line.Glyphs.GroupBy(g => cuts.Count(x => x < g.Bounds.CenterX));
            if (parts.Count(Prose) < 2) continue;
            if (previous is { } row &&
                line.Bounds.CenterY - row.CenterY <= Math.Max(row.Height, line.Bounds.Height) * 2.2) return true;
            previous = line.Bounds;
        }
        return false;
    }

    private static List<double> CellBoundaries(PdfLine[] lines)
    {
        var starts = new List<(double X, int Row, bool Gap)>();
        for (var row = 0; row < lines.Length; row++)
        {
            var glyphs = lines[row].Glyphs;
            starts.Add((glyphs[0].Bounds.Left, row, false));
            for (var j = 1; j < glyphs.Length; j++)
            {
                var g = glyphs[j];
                if (g.WordStart && g.Bounds.Left - glyphs[j - 1].Bounds.Right >= Math.Max(10, g.Bounds.Height * 1.25))
                    starts.Add((g.Bounds.Left, row, true));
            }
        }

        var cuts = new List<double>();
        foreach (var (x, _, gap) in starts.OrderBy(s => s.X))
        {
            if (!gap || cuts.Count > 0 && x - cuts[^1] < 12) continue;
            var aligned = starts.Where(s => Math.Abs(s.X - x) <= 2).Select(s => s.Row).Distinct();
            if (aligned.Take(3).Count() < 3) continue;
            var cut = x - 5;
            if (lines.Any(l => l.Glyphs.Any(g => g.Bounds.Left < cut + 1.5 && g.Bounds.Right > cut - 1.5)))
                continue;
            cuts.Add(cut);
        }
        return cuts;
    }

    private static void Split(List<PdfLine> rows, int index, List<double> cuts, int firstColumn)
    {
        var line = rows[index];
        var parts = line.Glyphs.GroupBy(g => cuts.Count(x => x < g.Bounds.CenterX));
        rows.RemoveAt(index);
        foreach (var part in parts)
        {
            var bounds = ScreenRect.FromBounds(part.Min(g => g.Bounds.Left), line.Bounds.Top,
                part.Max(g => g.Bounds.Right), line.Bounds.Bottom);
            rows.Insert(index++, new(bounds, part.ToArray(), line.Paragraph, firstColumn + part.Key));
        }
    }

    private static bool Inside(ScreenRect line, ScreenRect box) =>
        line.CenterY >= box.Top && line.CenterY <= box.Bottom &&
        line.Left >= box.Left - 2 && line.Right <= box.Right + 2;
}
