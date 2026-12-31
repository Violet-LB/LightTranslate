using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace LightTranslate.Infrastructure.Documents;

public static partial class PdfLayoutExtractor
{
    // 与框选共用同一套行、分栏和 PDF 坐标。仅为屏幕上这一页附加字形，不写入文献库。
    public static PdfTextLayer ReadPageText(DocumentLayout layout,DocumentPageInfo info,CancellationToken token)
    {
        if (!info.HasTextLayer || layout.Kind!=DocumentKind.Pdf || info.Width<=0 || info.Height<=0)
            return PdfTextLayer.Empty;
        token.ThrowIfCancellationRequested();
        using var document=PdfDocument.Open(layout.SourcePath);
        var page=document.GetPage(info.PageNumber);
        if (page.Rotation.Value%360!=0 || Math.Abs(page.Width-info.Width)>1 || Math.Abs(page.Height-info.Height)>1)
            return PdfTextLayer.Empty;

        var glyphs=new Dictionary<ScreenRect,PdfGlyph[]>();
        var words=BuildWords(page,page.Height,(word,box)=>
        {
            token.ThrowIfCancellationRequested();
            var letters=new List<PdfGlyph>();
            var space=false;
            foreach(var letter in word.Letters)
            {
                if (letter.TextOrientation!=TextOrientation.Horizontal) continue;
                if (string.IsNullOrWhiteSpace(letter.Value)) { space=true; continue; }
                var rect=ToDocumentRect(letter.GlyphRectangle,page.Height);
                if (rect.IsEmpty || !double.IsFinite(rect.Area) || letter.Value.Contains('�')) continue;
                var value=letter.Value.Replace("ﬁ","fi").Replace("ﬂ","fl").Replace("ﬀ","ff")
                    .Replace("ﬃ","ffi").Replace("ﬄ","ffl");
                letters.Add(new(value,rect,space));
                space=false;
            }
            if (letters.Count>0) glyphs.TryAdd(box,letters.ToArray());
        });
        token.ThrowIfCancellationRequested();
        if (glyphs.Count==0) return PdfTextLayer.Empty;
        var columns=PageColumns(layout, info, words);
        var groups=DocumentTextBlockBuilder.BuildLines(
            new(info.PageNumber,info.MediaBox,words,columns) {PageWidth=info.Width});
        var rows=new List<PdfLine>();
        foreach (var group in groups)
        {
            token.ThrowIfCancellationRequested();
            var line=group.Line;
            var threshold=Math.Max(DocumentTextBlockBuilder.WordJoinTolerancePoints,
                line.Style.FontSize*DocumentTextBlockBuilder.WordJoinToleranceRatio);
            foreach (var boxes in SeparateStackedLabels(line.WordRects))
            {
                var chars=new List<PdfGlyph>();
                foreach (var box in boxes)
                {
                    if (!glyphs.Remove(box,out var word)) continue;
                    if (PdfSelectionLayout.IsOverprint(chars, word)) continue;
                    var start=word[0] with { WordStart=true };
                    if (chars.Count>0)
                    {
                        var prev=chars[^1];
                        var gap=start.Bounds.Left-prev.Bounds.Right;
                        var distinctWords=char.IsLetter(prev.Text[^1]) && char.IsLetter(start.Text[0]);
                        if ((gap>threshold || distinctWords) &&
                            DocumentTextBlockBuilder.NeedsSpace(prev.Text[^1],start.Text[0]))
                            start=start with { SpaceBefore=true };
                    }
                    chars.Add(start);
                    for(int j=1;j<word.Length;j++) chars.Add(word[j]);
                }
                if (chars.Count==0) continue;
                var bounds=boxes.Aggregate((a,b)=>a.Union(b));
                // 段落解析为兼容旧版将通栏行编入 0 栏。选字时单独区分，避免拖回标题或横跨图注。
                var column=columns.Gutters.Count==1 && bounds.Left<columns.Gutters[0].Left &&
                    bounds.Right>columns.Gutters[0].Right ? -1 : group.ColumnIndex;
                rows.Add(new(bounds,chars.ToArray(),group.ParagraphIndex,column));
            }
        }
        var blocks = layout.Blocks.Where(b => b.PageNumber == info.PageNumber).ToArray();
        if (columns.IsMultiColumn || PdfSelectionLayout.SeparatePairedText(rows, info.Width))
        {
            var captions = blocks.Where(b =>
                b.Kind is DocumentBlockKind.FigureCaption or DocumentBlockKind.TableCaption or DocumentBlockKind.TableNote);
            PdfSelectionLayout.KeepCaptionsTogether(rows, info.Width, captions.Select(b => b.Rect));
        }
        var tables = blocks.Where(b => b.Kind == DocumentBlockKind.Table);
        PdfSelectionLayout.SeparateTableCells(rows, tables.Select(b => b.Rect));
        return new PdfTextLayer(rows);
    }

    // 小字号图注有时被合成一行。仅在两个词横向重叠、纵向完全分开时重新按行排列。
    private static IEnumerable<IReadOnlyList<ScreenRect>> SeparateStackedLabels(IReadOnlyList<ScreenRect> words)
    {
        var stacked=false;
        for(int i=1;i<words.Count&&!stacked;i++)
        {
            for(int j=i-1;j>=0 && words[j].Right>words[i].Left+1;j--)
            {
                if (words[j].Bottom<=words[i].Top || words[i].Bottom<=words[j].Top) { stacked=true;break; }
            }
        }
        if (!stacked) { yield return words; yield break; }
        var rows=new List<List<ScreenRect>>();
        foreach(var box in words.OrderBy(b=>b.CenterY))
        {
            if (rows.Count==0 || box.CenterY-rows[^1][0].CenterY>Math.Max(1.5,box.Height*.65)) rows.Add([]);
            rows[^1].Add(box);
        }
        foreach(var row in rows) yield return row.OrderBy(r=>r.Left).ToArray();
    }

    private static DocumentColumnLayout PageColumns(DocumentLayout layout, DocumentPageInfo info,
        IReadOnlyList<DocumentWord> words) =>
        info.ColumnGutters.Count==1
            ? new DocumentColumnLayout([ScreenRect.FromBounds(0,0,info.ColumnGutters[0].Left,info.Height),
                ScreenRect.FromBounds(info.ColumnGutters[0].Right,0,info.Width,info.Height)],info.ColumnGutters,"保留原文分栏")
            : DocumentColumnPolicy.ForPage(info.MediaBox, words, layout.Pages
                .Where(p => p.PageNumber < info.PageNumber && p.PageNumber >= info.PageNumber - 6 &&
                    Math.Abs(p.Width - info.Width) < 3)
                .SelectMany(p => p.ColumnGutters).ToArray());
}
