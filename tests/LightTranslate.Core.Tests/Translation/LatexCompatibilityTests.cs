using LightTranslate.Core.Translation;

namespace LightTranslate.Core.Tests.Translation;

public sealed class LatexCompatibilityTests
{
    [Theory]
    [InlineData(@"\left\| A \right\|_F", @"\left\Vert  A \right\Vert _F")]
    [InlineData(@"\lVert A\rVert", @"\Vert A\Vert")]
    [InlineData(@"\left| A \right|", @"\left| A \right|")]
    [InlineData(@"\dfrac{1}{2}+\tfrac12", @"\frac{1}{2}+\frac12")]
    [InlineData(@"\operatorname{softmax}", @"\mathrm{softmax}")]
    [InlineData(@"\operatorname*{arg\,max}", @"\mathrm{arg\,max}")]
    [InlineData(@"\operatornamed{X}\bigdata", @"\operatornamed{X}\bigdata")]
    [InlineData("a₁₂−b²", "a_{12}-b^{2}")]
    [InlineData("x⁻¹²", "x^{-12}")]
    [InlineData(@"ℝ^{n×m}", @"\mathbb{R}^{n\times m}")]
    [InlineData(@"\text{α ≤ β，准确率≥90%}", @"\text{α ≤ β，准确率≥90%}")]
    [InlineData(@"\begin{equation*}\label{eq:abc}a=b\end{equation*}", @"a=b")]
    [InlineData(@"\begin{array}{lr}a&b\\c&d\end{array}", @"\matrix{a&b\\c&d}")]
    [InlineData(@"x\notin A", @"x\,\text{∉}\, A")]
    [InlineData(@"A\subsetneq B", @"A\,\text{⊊}\, B")]
    [InlineData(@"x\hspace{.5em}y", @"x\,\,\,y")]
    [InlineData(@"\begin{alignedat}{2}x&=y &y&=z\end{alignedat}", @"\begin{align}x&=y &y&=z\end{align}")]
    [InlineData(@"\begin{multline*}a\\b\end{multline*}", @"\begin{align}a\\b\end{align}")]
    [InlineData(@"\begin{dcases}x&y\\a&b\end{dcases}", @"\cases{x&y\\a&b}")]
    [InlineData(@"a\coloneq b", @"a\coloneq b")]
    [InlineData(@"\mathscr{L}+\mathcal{L}", @"\mathscr{L}+\mathcal{L}")]
    [InlineData(@"\boldsymbol{\theta}\in\mathbb{R}^d", @"\boldsymbol{\theta}\in\mathbb{R}^d")]
    public void PreservesMeaningWhilePreparingCommonCommands(string input, string expected)
    {
        Assert.Equal(expected, LatexRenderPolicy.Prepare(input));
    }

    [Theory]
    [InlineData(@"\boxed{\frac{a}{b}}", true)]
    [InlineData(@"\boxed{x}+y", false)]
    [InlineData(@"\boxed{x", false)]
    [InlineData(@"\boxed{\{x,y\}}", true)]
    public void BoxMustCoverTheWholeExpressionForOuterFrame(string input, bool expected)
    {
        Assert.Equal(expected, LatexRenderPolicy.IsBoxed(input));
    }
}
