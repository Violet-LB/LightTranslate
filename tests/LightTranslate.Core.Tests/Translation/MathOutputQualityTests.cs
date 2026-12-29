using LightTranslate.Core.Translation;

namespace LightTranslate.Core.Tests.Translation;

public sealed class MathOutputQualityTests
{
    [Theory]
    [InlineData("模型 $p^\"$")]
    [InlineData("激活 $h_{j,1}^\",\\ldots,h_{j,L}^\"$")]
    [InlineData(@"结果 $\frac{x}{y$")]
    [InlineData("结果 $x^$")]
    public void NeedsRepair_DetectsMalformedOcrLatex(string text) =>
        Assert.True(MathOutputQuality.NeedsRepair("", text));

    [Fact]
    public void NeedsRepair_AcceptsValidCompositeScripts()
    {
        Assert.False(MathOutputQuality.NeedsRepair("",
            @"$\mathbf{h}^{\mathrm{base}}_{\ell,j}\in\mathbb{R}^d$"));
    }

    [Theory]
    [InlineData("差异 δℓ,0, ..., δℓ,k−1")]
    [InlineData("范围 0 ≤ j < k，且 k = 5")]
    [InlineData(@"结果 \frac{x_i}{2}")]
    [InlineData("结果 x_i")]
    [InlineData("结果 x²")]
    public void NeedsRepair_DetectsUnmarkedMath(string text) =>
        Assert.True(MathOutputQuality.NeedsRepair("", text));

    [Theory]
    [InlineData("普通中文译文，10,000 个样本。")]
    [InlineData(@"变量 $\delta_{\ell,0}$，范围 $0\le j<k$。")]
    [InlineData("代码 `x_i = 2`。")]
    [InlineData("```python\nx_i = 2\n```")]
    [InlineData("https://example.test/x_i?q=2")]
    [InlineData("1. 第一条\n2. 第二条\n3. 第三条")]
    [InlineData("价格 $5 和 $10。")]
    public void NeedsRepair_DoesNotTreatProseCodeOrCurrencyAsBrokenMath(string text) =>
        Assert.False(MathOutputQuality.NeedsRepair("", text));

    [Theory]
    [InlineData("中间层 ℓ = ⌊ L 2 ⌋ 2")]
    [InlineData("中间层 ℓ = ⌊\nL\n2\n⌋\n2\n，后文")]
    [InlineData("中间层\nL\n\n2\n\n⌋\n，后文")]
    public void HasBrokenLayout_FindsFlattenedAndStackedPdfFractions(string text) =>
        Assert.True(MathOutputQuality.HasBrokenLayout(text));

    [Fact]
    public void HasBrokenLayout_AcceptsStandardMultilineMath()
    {
        Assert.False(MathOutputQuality.HasBrokenLayout(
            "$$\\ell=\\left\\lfloor\n\\frac{L}{2}\n\\right\\rfloor$$"));
    }

    [Fact]
    public void NeedsRepair_DetectsMissingSourceMathButAcceptsExplicitUncertainty()
    {
        Assert.True(MathOutputQuality.NeedsRepair("$x_i$", "这是结果。"));
        Assert.False(MathOutputQuality.NeedsRepair("$x_i$", "[需核对：原文公式结构缺失]"));
    }

    [Fact]
    public void PreservesProse_RejectsDroppedOrRewrittenParagraphs()
    {
        const string before = "差异 δj，其中 0 ≤ j < k。后续内容。";
        Assert.True(MathOutputQuality.PreservesProse(before,
            @"差异 $\delta_j$，其中 $0\le j<k$。后续内容。"));
        Assert.True(MathOutputQuality.PreservesProse(before,
            @"差异 $\delta_j$，其中 [需核对：原文公式结构缺失]。后续内容。"));
        Assert.False(MathOutputQuality.PreservesProse(before, @"$\delta_j$"));
        Assert.False(MathOutputQuality.PreservesProse(before, @"差异 $\delta_j$，范围 $0\le j<k$。"));
        Assert.False(MathOutputQuality.PreservesProse("方法（Activation Difference Lens，ADL）δj",
            @"方法 $\delta_j$"));
        Assert.True(MathOutputQuality.SourceNeedsReview("We compute δj."));
        Assert.False(MathOutputQuality.SourceNeedsReview(@"We compute $\bar{\delta}_j$."));
    }
}
