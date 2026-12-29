using LightTranslate.Core.Translation;

namespace LightTranslate.Core.Tests.Translation;

public sealed class LatexSourcePolicyTests
{
    private const int WithinBudget = 1024;
    private const int OverBudget =
        LatexSourcePolicy.MaximumVisionImageBytes + 1;

    [Fact]
    public void Evaluate_ScreenshotDisabled_UsesTextOnly()
    {
        var decision = LatexSourcePolicy.Evaluate(
            "E = mc^2",
            WithinBudget,
            sendScreenshot: false);

        Assert.Equal(LatexSourceKind.TextOnly, decision.Kind);
        Assert.False(decision.UseImage);
        // 用户没开开关，不该提示「因为太大所以跳过了截图」。
        Assert.False(decision.ImageSkippedAsTooLarge);
    }

    [Fact]
    public void Evaluate_ScreenshotEnabledWithinBudget_UsesImage()
    {
        var decision = LatexSourcePolicy.Evaluate(
            "E = mc^2",
            WithinBudget,
            sendScreenshot: true);

        Assert.Equal(LatexSourceKind.Image, decision.Kind);
        Assert.True(decision.UseImage);
        Assert.True(decision.CanConvert);
    }

    [Fact]
    public void Evaluate_ScreenshotEnabledWithoutText_UsesImage()
    {
        var decision = LatexSourcePolicy.Evaluate(
            text: null,
            WithinBudget,
            sendScreenshot: true);

        Assert.Equal(LatexSourceKind.Image, decision.Kind);
    }

    [Fact]
    public void Evaluate_OverByteBudgetWithText_DowngradesAndReports()
    {
        var decision = LatexSourcePolicy.Evaluate(
            "E = mc^2",
            OverBudget,
            sendScreenshot: true);

        Assert.Equal(LatexSourceKind.TextOnly, decision.Kind);
        Assert.False(decision.UseImage);
        // 用户开了开关却没发图，必须让他知道。
        Assert.True(decision.ImageSkippedAsTooLarge);
    }

    [Fact]
    public void Evaluate_OverByteBudgetWithoutText_IsUnavailable()
    {
        var decision = LatexSourcePolicy.Evaluate(
            text: "   ",
            OverBudget,
            sendScreenshot: true);

        Assert.Equal(LatexSourceKind.Unavailable, decision.Kind);
        Assert.False(decision.CanConvert);
        Assert.True(decision.ImageSkippedAsTooLarge);
    }

    [Fact]
    public void Evaluate_ExactlyAtByteBudget_StillUsesImage()
    {
        // 边界必须钉死：上限是「不超过」，等于上限仍然发图。
        var decision = LatexSourcePolicy.Evaluate(
            "E = mc^2",
            LatexSourcePolicy.MaximumVisionImageBytes,
            sendScreenshot: true);

        Assert.Equal(LatexSourceKind.Image, decision.Kind);
    }

    [Fact]
    public void Evaluate_NoImageNoText_IsUnavailable()
    {
        var decision = LatexSourcePolicy.Evaluate(
            text: null,
            imageByteLength: 0,
            sendScreenshot: true);

        Assert.Equal(LatexSourceKind.Unavailable, decision.Kind);
        Assert.False(decision.ImageSkippedAsTooLarge);
    }

    [Fact]
    public void Evaluate_ScreenshotEnabledButNoImage_UsesTextOnly()
    {
        var decision = LatexSourcePolicy.Evaluate(
            "E = mc^2",
            imageByteLength: 0,
            sendScreenshot: true);

        Assert.Equal(LatexSourceKind.TextOnly, decision.Kind);
        Assert.False(decision.ImageSkippedAsTooLarge);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\r\n\t")]
    public void Evaluate_WhitespaceText_CountsAsNoText(string text)
    {
        var decision = LatexSourcePolicy.Evaluate(
            text,
            imageByteLength: 0,
            sendScreenshot: false);

        Assert.Equal(LatexSourceKind.Unavailable, decision.Kind);
    }
}
