using System.Text;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Reading;

/// <summary>当前页的字形与阅读顺序。一个字形可含多个 Unicode 码位，例如 PDF 连字。</summary>
public readonly record struct PdfGlyph(string Text, ScreenRect Bounds, bool SpaceBefore = false, bool WordStart = false);
public sealed record PdfLine(ScreenRect Bounds, PdfGlyph[] Glyphs, int Paragraph, int Column);
public readonly record struct PdfCaret(int Row, int Offset);
public sealed record PdfTextRange(string Text, ScreenRect[] Lines)
{
    // 两端都落在实际选中的字形上。这样从上一行末尾起选也能逐字收放。
    public PdfCaret Start { get; init; }
    public PdfCaret End { get; init; }
    public ScreenRect Bounds => Lines.Aggregate((a,b) => a.Union(b));
}

public sealed class PdfTextLayer
{
    public static readonly PdfTextLayer Empty = new([]);
    public IReadOnlyList<PdfLine> Rows { get; }
    private readonly ScreenRect[] _ink;

    public PdfTextLayer(IEnumerable<PdfLine> lines)
    {
        Rows = lines.Where(l => l.Glyphs.Length>0 && !l.Bounds.IsEmpty).ToArray();
        _ink = new ScreenRect[Rows.Count];
        for (var i = 0; i < Rows.Count; i++)
        {
            var bounds = Rows[i].Bounds;
            foreach (var glyph in Rows[i].Glyphs) bounds = bounds.Union(glyph.Bounds);
            _ink[i] = bounds;
        }
    }

    private bool TouchesGlyph(int row, ScreenPoint point)
    {
        var extent = _ink[row];
        if (point.X < extent.Left || point.X > extent.Right || point.Y < extent.Top || point.Y > extent.Bottom)
            return false;
        foreach (var glyph in Rows[row].Glyphs)
        {
            var b = glyph.Bounds;
            if (point.X >= b.Left && point.X <= b.Right && point.Y >= b.Top && point.Y <= b.Bottom)
                return true;
        }
        return false;
    }

    // 以 PDF 点为单位。只在文字行内起选，拖至字间、行末空白时允许吸附。
    public PdfCaret? Hit(ScreenPoint point, int? fromRow = null)
    {
        if (fromRow is { } index && (uint)index >= Rows.Count) return null;
        // 上下标、图中省略号或矩阵大括号可以伸出行框。仍落在本行真实字形上时，
        // 不能被纵向更近但光标处为空白的邻行抢走拖选终点。
        if (fromRow is { } source && TouchesGlyph(source, point))
            return new PdfCaret(source, OffsetAt(Rows[source].Glyphs, point.X));
        var best = -1;
        var cost = double.PositiveInfinity;
        var offset = 0;
        for (var i = 0; i < Rows.Count; i++)
        {
            var line = Rows[i];
            // 锁定起笔栏。光标越过栏缝时仍在本栏按垂直位置找最近的一行。
            if (fromRow is { } origin && line.Column != Rows[origin].Column) continue;
            var box = line.Bounds;
            var dy = Math.Abs(point.Y - box.CenterY);
            var dx = Math.Max(0, Math.Max(box.Left - point.X, point.X - box.Right));
            // 跨行终点和起点采用同一字形判定。不能让相邻公式行里的大片空白
            // 抢走正文字母。仍在起笔行内时保留字间吸附，避免在重叠行间跳动。
            var direct = TouchesGlyph(i, point) ||
                fromRow == i && dx == 0 && dy <= box.Height * .5;
            if (fromRow == null && !direct && (dy > box.Height * .5 + Math.Clamp(box.Height * .25, 1.25, 3) ||
                dx > Math.Clamp(box.Height * .45, 2, 5))) continue;

            var outside = Math.Max(0, dy - box.Height * .5);
            var score = direct ? -1 / (1 + dy) :
                outside * 2 + dy * .28 + Math.Min(dx, 28) * (fromRow == null ? .28 : .06);
            if (score >= cost) continue;
            if (fromRow == null)
            {
                var glyphs = line.Glyphs;
                var next = OffsetAt(glyphs, point.X);
                // 公式、上标和正文的行框有时重叠。当前行是空白时继续找下面的字形。
                if (!direct && next > 0 && next < glyphs.Length &&
                    point.X - glyphs[next - 1].Bounds.Right > Math.Max(4, box.Height * .68) &&
                    glyphs[next].Bounds.Left - point.X > Math.Max(4, box.Height * .68)) continue;
                offset = next;
            }
            cost = score;
            best = i;
        }
        if (best < 0) return null;
        return new PdfCaret(best, fromRow == null ? offset : OffsetAt(Rows[best].Glyphs, point.X));
    }

    private static int OffsetAt(PdfGlyph[] glyphs, double x)
    {
        var offset = 0;
        while (offset < glyphs.Length && x > glyphs[offset].Bounds.CenterX) offset++;
        return offset;
    }

    public PdfTextRange? WordAt(ScreenPoint point)
    {
        if (Hit(point) is not { } hit) return null;
        var chars = Rows[hit.Row].Glyphs;
        var index = Math.Min(hit.Offset, chars.Length - 1);
        if (index > 0 && Math.Abs(chars[index - 1].Bounds.CenterX - point.X) <
            Math.Abs(chars[index].Bounds.CenterX - point.X)) index--;
        index = ResolveOverlappingWord(chars, index, point);
        var first = index;
        var last = index;
        bool Letter(int n) => n >= 0 && n < chars.Length &&
            (char.IsLetterOrDigit(chars[n].Text, 0) || chars[n].Text == "_") &&
            !DocumentTextBlockBuilder.IsCjk(chars[n].Text[0]);
        // 文字层中的标点经常不带空格。只有两侧确实紧邻，连字符、撇号和小数点才能连词。
        bool Touching(int n)
        {
            var a = chars[n - 1].Bounds;
            var b = chars[n].Bounds;
            return !chars[n].SpaceBefore && b.Left - a.Right <= Math.Max(1.15, Math.Max(a.Height, b.Height) * .32);
        }
        bool Part(int n) => Letter(n) ||
            (chars[n].Text is "-" or "‐" or "‑" or "'" or "’" or "." && Letter(n - 1) && Letter(n + 1) &&
             Touching(n) && Touching(n + 1));
        // 脚注数字、紧排的图内标签可能没有可见空隙。双击仍应尊重原文件里的词边界。
        bool BreakBefore(int n) => chars[n].SpaceBefore || chars[n].WordStart && Letter(n - 1) && Letter(n);
        if (Part(index))
        {
            while (first > 0 && !BreakBefore(first) && Part(first - 1)) first--;
            while (last + 1 < chars.Length && !BreakBefore(last + 1) && Part(last + 1)) last++;
            if (last + 1 < chars.Length && char.IsDigit(chars[last].Text[^1]) &&
                chars[last + 1].Text is "%" or "％" && Touching(last + 1)) last++;
        }
        return Select(new(hit.Row, first), new(hit.Row, last + 1));
    }

    // 图中文字可能叠印在旧标签上，坐标并不总是从左到右递增。只有多个词框同时
    // 命中时才比较它们的物理中心，不改变普通文字的字间选择和原始复制顺序。
    private static int ResolveOverlappingWord(PdfGlyph[] chars, int index, ScreenPoint point)
    {
        var hits = 0;
        var nearest = index;
        var cost = double.PositiveInfinity;
        for (var start = 0; start < chars.Length;)
        {
            var end = start + 1;
            while (end < chars.Length && !chars[end].WordStart && !chars[end].SpaceBefore) end++;
            var left = chars[start].Bounds.Left;
            var right = chars[end - 1].Bounds.Right;
            if (point.X >= left && point.X <= right)
            {
                hits++;
                var distance = Math.Abs((left + right) / 2 - point.X);
                if (distance < cost)
                {
                    cost = distance;
                    nearest = start;
                    for (var i = start + 1; i < end; i++)
                        if (Math.Abs(chars[i].Bounds.CenterX - point.X) < Math.Abs(chars[nearest].Bounds.CenterX - point.X))
                            nearest = i;
                }
            }
            start = end;
        }
        return hits > 1 ? nearest : index;
    }

    // 旧存档可能把并排两栏合成一个正文块。只在两侧各有多行、纵向重叠、
    // 框内没有通栏行或表格单元格时，向阅读器提供两个独立的预览范围。
    public (ScreenRect Left, ScreenRect Right)? SplitBlock(ScreenRect block)
    {
        ScreenRect left = default, right = default;
        int a = 0, b = 0;
        foreach (var line in Rows)
        {
            var r = line.Bounds;
            if (r.CenterY < block.Top || r.CenterY > block.Bottom ||
                r.CenterX < block.Left || r.CenterX > block.Right) continue;
            if (line.Column == 0) left = a++ == 0 ? r : left.Union(r);
            else if (line.Column == 1) right = b++ == 0 ? r : right.Union(r);
            else return null;
        }
        if (a < 2 || b < 2 || left.Right >= right.Left ||
            Math.Min(left.Bottom, right.Bottom) <= Math.Max(left.Top, right.Top)) return null;
        return (left, right);
    }

    // 选整段沿用正文分段（含首行缩进和标题边界），不按外接矩形重读相邻栏。
    public PdfTextRange? ParagraphAt(ScreenPoint point,ScreenRect block)
    {
        if (block.IsEmpty || Hit(point) is not { } hit) return null;
        bool Inside(PdfLine line) => line.Column==Rows[hit.Row].Column &&
            line.Bounds.CenterY>=block.Top && line.Bounds.CenterY<=block.Bottom &&
            line.Bounds.CenterX>=block.Left && line.Bounds.CenterX<=block.Right;
        if (!Inside(Rows[hit.Row])) return null;
        var first=hit.Row;
        var last=hit.Row;
        // 并排示例的取字行可能按“左一、右一、左二、右二”排列。
        // 他栏的短行不会截断当前段落，选文仍只收集命中栏的文字。
        var column = Rows[hit.Row].Column;
        for (var i = hit.Row - 1; i >= 0; i--)
        {
            if (Rows[i].Column != column) continue;
            if (!Inside(Rows[i])) break;
            first = i;
        }
        for (var i = hit.Row + 1; i < Rows.Count; i++)
        {
            if (Rows[i].Column != column) continue;
            if (!Inside(Rows[i])) break;
            last = i;
        }
        return Select(new(first,0),new(last,Rows[last].Glyphs.Length));
    }

    // Shift 调整以完整字形为单位，跨行跳过另一栏，也不在行尾多停一次。
    public PdfCaret Step(PdfCaret from, bool forward, bool byLine = false)
    {
        if ((uint)from.Row >= Rows.Count) return from;
        var current = Rows[from.Row];
        var count = current.Glyphs.Length;
        if ((uint)from.Offset > count) return from;
        var step = forward ? 1 : -1;
        if (!byLine && (forward ? from.Offset < count : from.Offset > 0))
            return new(from.Row, from.Offset + step);

        for (var i = from.Row + step; (uint)i < Rows.Count; i += step)
        {
            if (Rows[i].Column != current.Column) continue;
            var next = Rows[i].Glyphs;
            if (!byLine) return new(i, forward ? 1 : next.Length - 1);
            var x = from.Offset == 0 ? current.Glyphs[0].Bounds.Left :
                current.Glyphs[from.Offset - 1].Bounds.Right;
            return new(i, OffsetAt(next, x));
        }
        return from;
    }

    public PdfTextRange? Select(PdfCaret start,PdfCaret end)
    {
        if (start==end || (uint)start.Row>=Rows.Count || (uint)end.Row>=Rows.Count) return null;
        if (Rows[start.Row].Column!=Rows[end.Row].Column) return null;
        if (start.Row>end.Row || start.Row==end.Row && start.Offset>end.Offset)
            (start,end)=(end,start);
        var ranges=new List<ScreenRect>();
        var result=new StringBuilder();
        var paragraph=new List<string>();
        var previous=-1;
        PdfCaret first = default, last = default;
        void Flush()
        {
            if (paragraph.Count==0) return;
            if (result.Length>0) result.Append("\n\n");
            result.Append(DocumentTextBlockBuilder.BuildParagraphText(paragraph));
            paragraph.Clear();
        }
        for(int i=start.Row;i<=end.Row;i++)
        {
            var row=Rows[i];
            var chars=row.Glyphs;
            int from=i==start.Row ? Math.Clamp(start.Offset,0,chars.Length) : 0;
            int to=i==end.Row ? Math.Clamp(end.Offset,0,chars.Length) : chars.Length;
            if (from>=to) continue;
            if (row.Column!=Rows[start.Row].Column) continue;
            if (ranges.Count == 0) first = new(i, from);
            last = new(i, to);
            if (row.Paragraph!=previous) Flush();
            var line=new StringBuilder();
            var bounds=chars[from].Bounds;
            for(int j=from;j<to;j++)
            {
                if (j>from && chars[j].SpaceBefore) line.Append(' ');
                line.Append(chars[j].Text);
                bounds=bounds.Union(chars[j].Bounds);
            }
            ranges.Add(ScreenRect.FromBounds(bounds.Left, Math.Min(row.Bounds.Top, bounds.Top),
                bounds.Right, Math.Max(row.Bounds.Bottom, bounds.Bottom)));
            paragraph.Add(line.ToString());
            previous=row.Paragraph;
        }
        Flush();
        return result.Length == 0 ? null : new PdfTextRange(result.ToString(), ranges.ToArray()) { Start = first, End = last };
    }
}
