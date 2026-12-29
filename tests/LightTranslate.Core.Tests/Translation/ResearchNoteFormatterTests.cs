using LightTranslate.Core.Translation;

namespace LightTranslate.Core.Tests.Translation;

public sealed class ResearchNoteFormatterTests
{
    [Fact]
    public void Format_PreservesFormulaReviewWarning()
    {
        var note = ResearchNoteFormatter.Format("source", "译文", "", mathNeedsReview: true);
        Assert.Contains("原文结构缺失", note);
        Assert.DoesNotContain("未完成", note);
    }

    [Fact]
    public void Format_PreservesEquationsParagraphsAndReferences()
    {
        const string source = "We obtain $x_i$ [12].\r\n\r\nThe effect is not significant.";
        const string translated = "得到 $x_i$ [12]。\n\n效应不显著。";
        const string latex = "$$\n\\hat{y}_i = \\frac{x_i}{2}\n$$";
        var note = ResearchNoteFormatter.Format(source, translated, latex);

        Assert.Contains(source.Replace("\r\n", "\n"), note);
        Assert.Contains(translated, note);
        Assert.Contains(latex, note);
        Assert.Contains("请补充论文标题、页码或链接", note);
        Assert.DoesNotContain("```", note);
        Assert.DoesNotContain("未完成", note);
    }

    [Fact]
    public void Format_MarksOcrAndPartialResults()
    {
        var note = ResearchNoteFormatter.Format("x_i", "部分译文", "", true, true);
        Assert.Contains("原文（OCR，需核对）", note);
        Assert.Contains("译文（未完成）", note);
        Assert.Contains("译文未完整生成", note);
        Assert.DoesNotContain("## 公式", note);
    }

    [Fact]
    public void Format_FormulaOnlyDoesNotInventSourceOrTranslation()
    {
        var note = ResearchNoteFormatter.Format("", "", "$$x^2$$");
        Assert.DoesNotContain("## 原文", note);
        Assert.DoesNotContain("## 译文", note);
        Assert.Contains("$$x^2$$", note);
        Assert.Contains("请核对上下标", note);
    }
}
