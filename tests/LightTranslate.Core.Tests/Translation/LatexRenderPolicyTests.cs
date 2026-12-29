using LightTranslate.Core.Translation;

namespace LightTranslate.Core.Tests.Translation;

public sealed class LatexRenderPolicyTests
{
    [Theory]
    [InlineData(@"\quad", 6)]
    [InlineData(@"\qquad", 12)]
    [InlineData(@"\enspace", 3)]
    [InlineData(@"\thinspace", 1)]
    public void Prepare_ConvertsStandardSpacingWithoutChangingMath(string command, int thinSpaces)
    {
        Assert.Equal(@"a" + string.Concat(Enumerable.Repeat(@"\,", thinSpaces)) + "b",
            LatexRenderPolicy.Prepare("a" + command + " b").Replace(" ", ""));
    }

    [Theory]
    [InlineData(@"\tag{1}", "(1)")]
    [InlineData(@"\tag {A.2}", "(A.2)")]
    [InlineData(@"\tag*{S1}", "S1")]
    public void Prepare_PreservesEquationNumber(string tag, string expected)
    {
        Assert.Equal(@"x=y\,\,\,\,\,\,\text{" + expected + "}", LatexRenderPolicy.Prepare("x=y" + tag));
    }

    [Fact]
    public void Prepare_DoesNotRewriteMathFontsOrLongerCommandNames()
    {
        const string formula = @"\mathbb{E}_{x\sim\mathcal{D}}[R(x)] + \quadratic + \quadruple";
        Assert.Equal(formula, LatexRenderPolicy.Prepare(formula));
    }
}
