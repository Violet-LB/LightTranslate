using LightTranslate.Core.Text;

namespace LightTranslate.Core.Tests.Text;

public sealed class SelectionTextPolicyTests
{
    [Theory]
    [InlineData(null, SelectionRejectionReason.Empty)]
    [InlineData("   ", SelectionRejectionReason.Empty)]
    [InlineData("a", SelectionRejectionReason.TooShort)]
    [InlineData("12345", SelectionRejectionReason.MissingEnglishLetter)]
    [InlineData("中文。", SelectionRejectionReason.MissingEnglishLetter)]
    [InlineData("……", SelectionRejectionReason.TooShort)]
    public void Evaluate_RejectsUnsupportedSelections(
        string? candidate,
        SelectionRejectionReason expectedReason)
    {
        var result = SelectionTextPolicy.Evaluate(candidate);

        Assert.False(result.ShouldOfferTranslation);
        Assert.Equal(expectedReason, result.RejectionReason);
    }

    [Fact]
    public void Evaluate_TrimsOuterWhitespaceAndPreservesInternalLineBreaks()
    {
        var result = SelectionTextPolicy.Evaluate("  First line.\r\nSecond line.  ");

        Assert.True(result.ShouldOfferTranslation);
        Assert.Equal("First line.\r\nSecond line.", result.Text);
    }

    [Theory]
    [InlineData(7_999, false)]
    [InlineData(8_000, false)]
    [InlineData(8_001, true)]
    public void Evaluate_AppliesEightThousandCharacterBoundary(int length, bool exceedsLimit)
    {
        var result = SelectionTextPolicy.Evaluate(new string('a', length));

        Assert.True(result.ShouldOfferTranslation);
        Assert.Equal(exceedsLimit, result.ExceedsTranslationLimit);
    }
}

