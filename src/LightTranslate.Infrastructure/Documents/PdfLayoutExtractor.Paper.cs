using System.Text.RegularExpressions;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Infrastructure.Documents;

public static partial class PdfLayoutExtractor
{
    private static double PlacedObject(ScreenRect rect, IReadOnlyList<ExtractedParagraph> paragraphs,bool figure)
    {
        var caption = paragraphs.Where(p => AcademicRegions.OverlapX(rect,p.Rect)>.55 &&
            (figure ? DocumentCaptionPolicy.HasFigurePrefix(p.PlainText) && p.Rect.Top-rect.Bottom is >= -2 and < 38 :
                DocumentCaptionPolicy.HasTablePrefix(p.PlainText) && rect.Top-p.Rect.Bottom is >= -3 and < 50))
            .OrderBy(p=>Math.Abs(figure ? p.Rect.Top-rect.Bottom : rect.Top-p.Rect.Bottom)).FirstOrDefault();
        return caption == null ? PlaceholderOrder(rect,paragraphs) : caption.ReadingGroup + (figure ? -.35 : .35);
    }

    private static readonly Regex Affiliation = new(
        @"\b(?:authors?|supported by|acknowledg(?:e)?ment|department|universit(?:y|ies)|laboratory|institut(?:e|ion)|faculty|school of|contributed equally|correspondence|funding|grant|received|college|e-?mail)\b|单位|基金|通讯作者|通信作者|学院|大学|研究所|等同贡献",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    // 独立的 Abstract 标题和正文分开保留，以便回填时仍各自使用原来的字号。
    // 只有在同栏看到了明确的下一节或关键词，才合并被段距/首行缩进切开的多段摘要。
    private static IReadOnlyList<ExtractedParagraph> JoinAbstract(IReadOnlyList<ExtractedParagraph> source,
        IReadOnlyList<DocumentWord> words,ScreenRect page)
    {
        var heading=source.ToList().FindIndex(p=>AcademicParagraphs.IsAbstract(p.PlainText));
        if (heading<0) return source;
        var first=heading+(AcademicParagraphs.IsAbstractLabel(source[heading].PlainText)?1:0);
        if (first>=source.Count) return source;
        var start=source[first];
        var previous=start;
        for (var i=first+1; i<source.Count; i++)
        {
            var next=source[i];
            var gap=next.Rect.Top-previous.Rect.Bottom;
            if (gap < -2 || gap>Math.Max(36,3*start.Style.FontSize) ||
                AcademicRegions.OverlapX(start.Rect,next.Rect)<.6) break;
            if (AcademicParagraphs.IsKeywords(next.PlainText) ||
                AcademicParagraphs.IsHeading(next.PlainText,next.Style))
            {
                if (i==first+1) break;
                var lines=source.Skip(first).Take(i-first).SelectMany(p=>p.Lines).ToArray();
                var joined=BuildParagraph(lines,words,page,first);
                if (joined.Text.Length>8000) break;
                return source.Take(first).Append(joined).Concat(source.Skip(i))
                    .Select((p,index)=>p with {ReadingGroup=index}).ToArray();
            }
            if (Math.Abs(next.Style.FontSize-start.Style.FontSize)>1 ||
                Math.Abs(next.Rect.Left-start.Rect.Left)>start.Style.FontSize*2 ||
                AcademicParagraphs.CaptionLine(next.PlainText) || next.Style.Monospace) break;
            previous=next;
        }
        return source;
    }

    private static void OrganizeFrontPage(List<PageItem> items, ScreenRect page,double bodyFont)
    {
        var label=items.FindIndex(item=>item.Paragraph is { } p && AcademicParagraphs.IsAbstractLabel(p.PlainText));
        if (label>=0 && label+1<items.Count && items[label+1] is { Kind:DocumentBlockKind.Body } body &&
            body.Rect.Top-items[label].Rect.Bottom is >= -1 and < 42 &&
            AcademicRegions.OverlapX(items[label].Rect,body.Rect)>.65)
        {
            items[label]=items[label] with { Kind=DocumentBlockKind.Heading };
            items[label+1]=body with { Kind=DocumentBlockKind.Abstract };
        }
        var title = items.FirstOrDefault(item => item.Kind == DocumentBlockKind.Title);
        var lead = items.FirstOrDefault(item => item.Kind == DocumentBlockKind.Abstract ||
            item.Kind == DocumentBlockKind.Heading && AcademicParagraphs.IsAbstract(item.Paragraph!.PlainText));
        if (title is null || lead is null || title.Rect.Top >= lead.Rect.Top) return;
        var byline = items.Where(item => item.Order > title.Order && item.Order < lead.Order &&
            item.Kind is DocumentBlockKind.Body or DocumentBlockKind.Heading && item.Rect.Top >= title.Rect.Bottom-1 &&
            item.Rect.Bottom < lead.Rect.Top && item.Rect.Top < page.Height*.45 && item.Paragraph != null &&
            !AcademicParagraphs.IsHeading(item.Paragraph.PlainText,item.Paragraph.Style) &&
            item.Paragraph.Style.FontSize < title.Paragraph!.Style.FontSize*.92).ToArray();
        foreach (var author in byline)
            items[items.IndexOf(author)] = author with { Kind = DocumentBlockKind.Author };

        var keywords = items.FirstOrDefault(item=>item.Kind == DocumentBlockKind.Keywords);
        if (keywords != null && lead.Kind == DocumentBlockKind.Abstract)
            items[items.IndexOf(keywords)] = keywords with { Order = lead.Order + .08 };

        // 首页常在摘要下方放置小字基金信息及单位。只折叠明确包含隶属信息的段落。
        var credits = items.Where(item => item.Kind == DocumentBlockKind.Body &&
            item.Rect.Top > page.Height*.56 && item.Rect.Top > lead.Rect.Top &&
            item.Paragraph is { } p && p.Style.FontSize <= bodyFont*.91 && Affiliation.IsMatch(p.PlainText)).ToArray();
        if (credits.Length == 0) return;
        var union = credits.Select(item => item.Rect).Aggregate((a,b)=>a.Union(b));
        var notes = credits.Select(x=>x.Paragraph!).ToArray();
        var joined = notes[0] with
        {
            Text = string.Join("\n",notes.Select(n=>n.PlainText)),
            PlainText = string.Join("\n",notes.Select(n=>n.PlainText)),
            Rect = union, Spans = [], TextLines = notes.SelectMany(p=>p.Lines).ToArray()
        };
        foreach (var credit in credits) items.Remove(credit);
        items.Add(new PageItem(union,lead.Order-.10,joined,DocumentBlockKind.AuthorNote));
    }
}
