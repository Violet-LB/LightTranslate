using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Text;
using LightTranslate.Infrastructure.Documents;
using LightTranslate.Infrastructure.Documents.Pdf;
using PdfSharpCore.Drawing;
using SharpDocument=PdfSharpCore.Pdf.PdfDocument;

namespace LightTranslate.Infrastructure.Reading;

/// <summary>保留原 PDF 页并加宽页边。使用独立可选中的文字层写译注，按需延长页面，绝不截断笔记。</summary>
public static class MarginPdf
{
    private sealed record Entry(string Id, ScreenRect Rect, string Label, string Translation, string Comment,
        MarginMarkup? Markup, IReadOnlyList<ScreenRect>? Lines = null);
    private sealed record Card(int Number, Entry Item, bool Left, List<PdfTextRun> Runs, double Height,
        double Desired, List<NoteMathLayout.Picture> Images, double Top = 0);
    private sealed record Spread(DocumentPageInfo Page, double Width,double Height,double PaperX,
        double LaneWidth,Card[] Notes);

    private static Entry[] Entries(ReadingSnapshot book,int page)
    {
        var notes=book.Notes.ToDictionary(n=>n.BlockId);
        var result=new List<Entry>();
        foreach(var block in ReadingGuide.VisibleBlocks(book.Layout).Where(b=>b.PageNumber==page&&!b.Rect.IsEmpty))
        {
            var note=notes.GetValueOrDefault(block.Id);
            if (note==null && string.IsNullOrWhiteSpace(block.Translation))continue;
            var comment=note?.Comment??"";
            if(comment.Length==0 && note?.Excerpt.Length>0) comment=note.Excerpt;
            result.Add(new(block.Id, block.Rect, ReadingGuide.Describe(block.Kind), block.Translation ?? "",
                comment, note?.Markup));
        }
        foreach(var n in book.Annotations.Where(n=>n.Page==page))
        {
            var title=n.DisplayLabel.Length>55 ? ReadingGuide.Snippet(n.DisplayLabel,length:55) : n.DisplayLabel;
            result.Add(new("area-" + n.Id.ToString("N"), n.Bounds, title, n.MarginTranslation, n.Comment,
                n.Markup, n.TextLines));
        }
        return result.OrderBy(e=>e.Rect.Top).ThenBy(e=>e.Rect.Left).ToArray();
    }

    private static Spread Plan(ReadingSnapshot book, DocumentPageInfo page, Entry[] entries, PdfDocumentWriter writer,
        NoteMathLayout math, CancellationToken token)
    {
        var lane=Math.Clamp(page.Width*.396,205,295);
        var side=book.Appearance.MarginSides;
        var leftWidth=side==MarginSides.Right?0:lane;
        var rightWidth=side==MarginSides.Left?0:lane;
        var width=leftWidth+page.Width+rightWidth;
        var textWidth=lane-42;
        var cards=new List<Card>();
        for(var n=0;n<entries.Length;n++)
        {
            token.ThrowIfCancellationRequested();
            var entry=entries[n];
            var left=side==MarginSides.Left || side!=MarginSides.Right &&
                book.LeftMargins.GetValueOrDefault(entry.Id,entry.Rect.CenterX<page.Width*.49);
            var runs=new List<PdfTextRun>();
            var images = new List<NoteMathLayout.Picture>();
            var y=8d;
            void Write(string value,double size,bool bold)
            {
                if(string.IsNullOrWhiteSpace(value))return;
                if (!bold && math.Layout(writer, value, size, textWidth) is { } mixed)
                {
                    foreach (var row in mixed)
                    {
                        runs.AddRange(row.Text.Select(r => r with { Top = y + r.Top }));
                        images.AddRange(row.Images.Select(p => p with { Top = y + p.Top }));
                        y += row.Height;
                    }
                    y += 4;
                    return;
                }
                var lines=writer.WrapText(value,size,textWidth).ToArray();
                // 利用卡片内侧留白悬挂句末标点，避免句号或逗号孤立在下一行。
                for(var i=1;i<lines.Length;i++)
                {
                    const string ending="，。！？；：、）》】〕％…”.!?;:,)]%";
                    while(lines[i-1].Length>0 && lines[i].Length>0 && ending.Contains(lines[i][0]) &&
                        writer.MeasureText(lines[i-1]+lines[i][0],size)<textWidth+size*1.15)
                    {
                        lines[i-1]+=lines[i][0];
                        lines[i]=lines[i][1..];
                    }
                }
                foreach(var line in lines)
                {
                    if(line.Length==0)continue;
                    runs.Add(new(line,0,y,size,textWidth+size*1.15,Bold:bold));
                    y+=size*1.55;
                }
                y+=4;
            }
            var description = entry.Markup?.Description;
            Write($"{n + 1:00}　{entry.Label}" + (string.IsNullOrEmpty(description) ? "" : " · " + description), 11, true);
            Write(entry.Translation,10.2,false);
            if(entry.Comment.Length>0)
            {
                Write("我的笔记",9.2,true);
                Write(entry.Comment,10,false);
            }
            foreach (var part in NotebookExport.MarkupParts(entry.Markup))
            {
                if (part.Png == null)
                {
                    if (part.Text.StartsWith("图注　", StringComparison.Ordinal)) Write(part.Text, 9.25, false);
                    continue;
                }
                var scale = Math.Min(textWidth / part.Width, Math.Min(225d / part.Height, .8));
                var w = part.Width * scale;
                var h = part.Height * scale;
                images.Add(new(part.Png, (textWidth - w) / 2, y + 2, w, h));
                y += h + 9;
            }
            if (entry.Translation.Length == 0 && entry.Comment.Length == 0 && images.Count == 0)
                Write("已摘录原页选区", 9.5, false);
            var pos=book.MarginPositions.TryGetValue(entry.Id,out var fraction)?fraction*page.Height:entry.Rect.Top;
            cards.Add(new Card(n + 1, entry, left, runs, y + 4, Math.Max(0, pos - 31), images));
        }
        var placed=new List<Card>();
        var height=page.Height;
        foreach(var group in cards.GroupBy(c=>c.Left))
        {
            var current=group.ToArray();
            var tops=MarginLayout.Arrange(current.Select(c=>new MarginPlacement(c.Desired,c.Height)).ToArray(),
                Math.Max(1,page.Height-58),0,11);
            for(var i=0;i<current.Length;i++)
            {
                var top=tops[i]+32;
                placed.Add(current[i] with {Top=top});
                height=Math.Max(height,top+current[i].Height+18);
            }
        }
        if(height>14380 || width>14380)
            throw new InvalidDataException("这一页的译注超出 PDF 大小限制，请用 Word 或研究笔记分项导出。");
        return new Spread(page,width,height,leftWidth,lane,placed.ToArray());
    }

    private static void DrawLinks(XGraphics surface, Spread spread)
    {
        var blue=XColor.FromArgb(55,88,119);
        var red=XColor.FromArgb(178,70,46);
        var hair=new XPen(XColor.FromArgb(208,207,200),.48);
        if(spread.PaperX>0) surface.DrawLine(hair,spread.PaperX,0,spread.PaperX,spread.Height);
        var right=spread.PaperX+spread.Page.Width;
        if(right<spread.Width) surface.DrawLine(hair,right,0,right,spread.Height);
        foreach(var card in spread.Notes)
        {
            var anchor=card.Item.Rect;
            var color = card.Item.Markup?.Color switch
            {
                MarginColor.Amber => XColor.FromArgb(204, 133, 16),
                MarginColor.Coral => XColor.FromArgb(209, 77, 61),
                MarginColor.Teal => XColor.FromArgb(15, 137, 116),
                MarginColor.Blue => XColor.FromArgb(45, 111, 197),
                MarginColor.Violet => XColor.FromArgb(134, 88, 187),
                _ => card.Item.Id.StartsWith("area-", StringComparison.Ordinal) ? red : blue
            };
            var pen=new XPen(color,.65);
            var lo=card.Left?17:right+23;
            var hi=lo+spread.LaneWidth-40;
            surface.DrawLine(pen,lo,card.Top,hi,card.Top);
            var rect=PageAnnotationPolicy.Clip(anchor.Inflate(card.Item.Label=="标题"?6.5:2.8),spread.Page.Width,spread.Page.Height);
            if(rect.IsEmpty)continue;
            var fromLeft=anchor.Width>spread.Page.Width*.55?card.Left:anchor.CenterX<spread.Page.Width*.5;
            var edge=card.Left?spread.PaperX:right;
            var sign=card.Left?-1d:1d;
            var x=spread.PaperX+rect.Left;
            var tone = new XSolidBrush(XColor.FromArgb(36, color.R, color.G, color.B));
            if (card.Item.Lines is { Count: > 0 } lines)
            {
                foreach (var line in lines)
                {
                    var underlineOnly = card.Item.Markup?.UnderlineOnly == true;
                    if (!underlineOnly) surface.DrawRectangle(tone, spread.PaperX + line.Left, line.Top, line.Width, line.Height);
                    surface.DrawLine(underlineOnly ? new XPen(color, 1.1) : pen, spread.PaperX + line.Left,
                        line.Bottom + .45, spread.PaperX + line.Right, line.Bottom + .45);
                }
            }
            else if (card.Item.Id.StartsWith("area-", StringComparison.Ordinal))
            {
                // 选区可能紧贴下一行字。只在左右画括线，正文之上用淡色。
                var shade = card.Item.Markup is { Color: not MarginColor.Auto } ? tone :
                    new XSolidBrush(XColor.FromArgb(18, 231, 164, 64));
                surface.DrawRectangle(shade,spread.PaperX+anchor.Left,anchor.Top,anchor.Width,anchor.Height);
                foreach(var offset in new[]{0d,rect.Width})
                {
                    var step=offset==0?3.5:-3.5;
                    surface.DrawLine(pen,x+offset,anchor.Top,x+offset,anchor.Bottom);
                    surface.DrawLine(pen,x+offset,anchor.Top,x+offset+step,anchor.Top);
                    surface.DrawLine(pen,x+offset,anchor.Bottom,x+offset+step,anchor.Bottom);
                }
            }
            else if(spread.Notes.Length<=5)
                surface.DrawRectangle(pen,x,rect.Top,rect.Width,rect.Height);
            else
                surface.DrawLine(pen,fromLeft?x: x+rect.Width, rect.Top, fromLeft?x:x+rect.Width,rect.Bottom);
            if(fromLeft!=card.Left) continue;
            var y=rect.Top+Math.Min(6,rect.Height/2);
            var dest=card.Left?hi:lo;
            surface.DrawBezier(pen,new XPoint(edge,y),new XPoint(edge+sign*12,y),
                new XPoint(edge+sign*7,card.Top),new XPoint(dest,card.Top));
        }
    }

    public static string Write(string target, ReadingSnapshot book, CancellationToken token,
        Func<MathTextPart, byte[]?>? typeset = null)
    {
        var layout=book.Layout;
        if(layout.Kind!=DocumentKind.Pdf || !Path.GetExtension(target).Equals(".pdf",StringComparison.OrdinalIgnoreCase) ||
           Path.GetFullPath(target).Equals(Path.GetFullPath(layout.SourcePath),StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请将页边译注保存到另一个 PDF 文件。");
        return Render(book, token, typeset, doc =>
        {
            using var stream=new FileStream(target,FileMode.CreateNew,FileAccess.Write);
            doc.Save(stream,false);
        });
    }

    public static string Write(Stream stream, ReadingSnapshot book, CancellationToken token,
        Func<MathTextPart, byte[]?>? typeset = null) =>
        Render(book, token, typeset, doc => doc.Save(stream, false));

    private static string Render(ReadingSnapshot book, CancellationToken token, Func<MathTextPart, byte[]?>? typeset,
        Action<SharpDocument> save)
    {
        var layout=book.Layout;
        var loaded=PdfDocumentExporter.LoadDefaultFont();
        if(loaded.Font==null)throw new InvalidDataException("当前电脑无法嵌入中文字体。");
        using var writer=new PdfDocumentWriter {Font=loaded.Font};
        var pages=new List<Spread>();
        var math = new NoteMathLayout(typeset, token);
        foreach(var page in layout.Pages)
        {
            token.ThrowIfCancellationRequested();
            var entries=Entries(book,page.PageNumber);
            if(entries.Length==0)continue;
            var spread = Plan(book, page, entries, writer, math, token);
            var runs=new List<PdfTextRun>();
            foreach(var side in spread.Notes.GroupBy(c=>c.Left))
            {
                var left=side.Key?17:spread.PaperX+page.Width+23;
                runs.Add(new($"第 {page.PageNumber} 页   /   页边译注",left,10,9,spread.LaneWidth-40));
                foreach(var card in side)
                    runs.AddRange(card.Runs.Select(line => line with { Left = left + line.Left, Top = line.Top + card.Top }));
            }
            // 角标同样是文字，交换卡片左右后仍可凭编号回查。
            foreach(var markers in spread.Notes.GroupBy(c=>c.Item.Rect.Width>page.Width*.55?c.Left:c.Item.Rect.CenterX<page.Width*.5))
            {
                var group=markers.OrderBy(c=>c.Item.Rect.Top).ToArray();
                var tops=MarginLayout.Arrange(group.Select(c=>new MarginPlacement(c.Item.Rect.Top,10)).ToArray(),page.Height,0,3);
                for(var k=0;k<group.Length;k++)
                {
                    var x=markers.Key?spread.PaperX+4:spread.PaperX+page.Width-19;
                    runs.Add(new(group[k].Number.ToString("00"),x,tops[k],8.5,16,Bold:true));
                }
            }
            pages.Add(spread);
            writer.AddPage(new PdfPageComposite(pages.Count,spread.Width,spread.Height,null,[],NoteScriptFallback.Apply(runs,loaded.Font)));
        }
        if(pages.Count==0)throw new InvalidDataException("请先翻译一段、圈选或添加笔记。");
        using var overlay=new MemoryStream();
        writer.Write(overlay);
        using var original=XPdfForm.FromFile(layout.SourcePath);
        using var notes=XPdfForm.FromStream(new MemoryStream(overlay.ToArray()));
        using var export=new SharpDocument();
        for(var i=0;i<pages.Count;i++)
        {
            token.ThrowIfCancellationRequested();
            var spread=pages[i];
            var page=export.AddPage();
            page.Width=XUnit.FromPoint(spread.Width);
            page.Height=XUnit.FromPoint(spread.Height);
            using var paper=XGraphics.FromPdfPage(page);
            original.PageNumber=spread.Page.PageNumber;
            notes.PageNumber=i+1;
            paper.DrawImage(original, new XRect(spread.PaperX,0,spread.Page.Width,spread.Page.Height));
            var beforeLinks = paper.Save();
            DrawLinks(paper,spread);
            paper.Restore(beforeLinks);
            paper.DrawImage(notes,new XRect(0,0,spread.Width,spread.Height));
            foreach (var card in spread.Notes)
            {
                var left = card.Left ? 17 : spread.PaperX + spread.Page.Width + 23;
                foreach (var image in card.Images)
                {
                    token.ThrowIfCancellationRequested();
                    using var png = XImage.FromStream(() => new MemoryStream(image.Png, false));
                    paper.DrawImage(png, new XRect(left + image.Left, card.Top + image.Top, image.Width, image.Height));
                }
            }
        }
        token.ThrowIfCancellationRequested();
        save(export);
        var extended=pages.Any(spread=>spread.Height>spread.Page.Height+1);
        return $"已导出 {pages.Count} 个原页和 {pages.Sum(p=>p.Notes.Length)} 条译注。"+
            (extended ? "部分页面已加长，打印前请预览缩放。" : "")+
            math.Hint + (writer.MissingCharacters.Count == 0 ? "" : "当前字体有缺字，请核对公式和符号。");
    }
}
