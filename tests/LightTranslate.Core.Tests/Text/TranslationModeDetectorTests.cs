using LightTranslate.Core.Text;

namespace LightTranslate.Core.Tests.Text;

public sealed class TranslationModeDetectorTests
{
    [Theory]
    [InlineData("example")]
    [InlineData("state-of-the-art")]
    [InlineData("don't")]
    [InlineData("O’Reilly")]
    public void Detect_ReturnsWordForSupportedSingleWordForms(string text)
    {
        Assert.Equal(TranslationMode.Word, TranslationModeDetector.Detect(text));
    }

    [Theory]
    [InlineData("two words")]
    [InlineData("word.")]
    [InlineData("123")]
    [InlineData("英文")]
    public void Detect_ReturnsParagraphForOtherContent(string text)
    {
        Assert.Equal(TranslationMode.Paragraph, TranslationModeDetector.Detect(text));
    }
}
