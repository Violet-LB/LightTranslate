using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;

namespace LightTranslate.Infrastructure.Documents;

// 只修正当前页的取字范围，不改变文献库中的段落、原图和批注坐标。
internal static class PdfSelectionLayout
{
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

    private static bool Inside(ScreenRect line, ScreenRect box) =>
        line.CenterY >= box.Top && line.CenterY <= box.Bottom &&
        line.Left >= box.Left - 2 && line.Right <= box.Right + 2;
}
