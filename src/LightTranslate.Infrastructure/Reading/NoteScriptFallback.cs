using System.Text;
using LightTranslate.Infrastructure.Documents.Pdf;

namespace LightTranslate.Infrastructure.Reading;

/// <summary>有些中文正文字体没有 Unicode 上下标。单独排基字符，并在 ActualText 中保留原始标量。</summary>
internal static class NoteScriptFallback
{
    public static PdfTextRun[] Apply(IEnumerable<PdfTextRun> runs, TrueTypeFont font) =>
        runs.SelectMany(r=>Split(r,font)).ToArray();

    private static IEnumerable<PdfTextRun> Split(PdfTextRun run,TrueTypeFont font)
    {
        var left=run.Left;
        var start=0;
        for(var i=0;i<run.Text.Length;i++)
        {
            var c=run.Text[i];
            var lowered=c is >= '\u2080' and <= '\u209C' or >= '\u1D62' and <= '\u1D6A' or '\u2C7C';
            var raised=c is >= '\u2070' and <= '\u207F' or '\u00B9' or '\u00B2' or '\u00B3';
            if((!lowered&&!raised)||font.HasGlyph(c))continue;
            var original=c.ToString();
            var glyph=original.Normalize(NormalizationForm.FormKC);
            if(glyph.Length!=1 || glyph==original || !font.HasGlyph(glyph[0]))continue;
            if(start<i)
            {
                var prior=run.Text[start..i];
                yield return run with {Left=left,Text=prior};
                left+=font.MeasureWidth(prior,run.FontSize);
            }
            var size=run.FontSize*.73;
            yield return run with
            {
                Text=glyph,Left=left,Top=run.Top+(lowered?.47:-.12)*run.FontSize,FontSize=size,ActualText=original
            };
            left+=font.MeasureWidth(glyph,size);
            start=i+1;
        }
        if(start==0)yield return run;
        else if(start<run.Text.Length)yield return run with {Left=left,Text=run.Text[start..]};
    }
}
