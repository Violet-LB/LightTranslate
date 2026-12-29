using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using UglyToad.PdfPig;

namespace LightTranslate.Infrastructure.Documents;

public static partial class PdfLayoutExtractor
{
    /// <summary>取选框内的完整词。仅使用 PDF 文本层，不自动发送位图或旁边的文字。</summary>
    public static Task<string> SelectedTextAsync(DocumentLayout layout,int pageNumber,ScreenRect bounds,
        CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        var info = layout.Pages.FirstOrDefault(p=>p.PageNumber == pageNumber);
        if (layout.Kind != DocumentKind.Pdf || info == null || bounds.IsEmpty) return "";
        var rect = PageAnnotationPolicy.Clip(bounds,info.Width,info.Height);
        if (rect.IsEmpty) return "";
        using var document = PdfDocument.Open(layout.SourcePath);
        var page = document.GetPage(pageNumber);
        if (page.Rotation.Value % 360 != 0 ||
            Math.Abs(page.Width-info.Width)>1 || Math.Abs(page.Height-info.Height)>1) return "";
        var words = BuildWords(page,page.Height);
        var columns = PageColumns(layout, info, words);
        token.ThrowIfCancellationRequested();
        return TextInRegion(pageNumber,info.MediaBox,words,columns,rect);
    },token);

    public static string TextInRegion(int number,ScreenRect page,IReadOnlyList<DocumentWord> words,
        DocumentColumnLayout columns,ScreenRect rect)
    {
        var chosen = words.Where(w=>AcademicRegions.HasCenter(rect,w.Rect)).ToArray();
        if (chosen.Length == 0) return "";
        var groups = DocumentTextBlockBuilder.BuildLines(new(number,page,chosen,columns) { PageWidth=page.Width });
        return string.Join("\n\n",groups.GroupBy(g=>g.ParagraphIndex)
            .Select(para=>DocumentTextBlockBuilder.BuildParagraphText(para.Select(g=>g.Line.Text).ToArray()))).Trim();
    }
}
