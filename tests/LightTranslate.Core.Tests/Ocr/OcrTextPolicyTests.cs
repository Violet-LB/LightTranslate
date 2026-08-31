using LightTranslate.Core.Ocr;

namespace LightTranslate.Core.Tests.Ocr;

public sealed class OcrTextPolicyTests
{
    [Fact]
    public void Normalize_CleansControlCharactersAndHorizontalSpacing()
    {
        const string input =
            "\r\n  Academic\t  research\u0000  \r\n\r\n\r\n patient care. \r\n";

        var result = OcrTextPolicy.Normalize(input);

        Assert.Equal(
            "Academic research\n\npatient care.",
            result);
    }

    [Theory]
    [InlineData("Academic paper", true)]
    [InlineData("12345", false)]
    [InlineData("中文文字", false)]
    [InlineData(" \r\n ", false)]
    public void ContainsValidEnglish_UsesSelectionSafetyRules(
        string text,
        bool expected)
    {
        Assert.Equal(
            expected,
            OcrTextPolicy.ContainsValidEnglish(text));
    }

    [Fact]
    public void OcrImage_RejectsAccessAfterDispose()
    {
        var image = new OcrImage([1, 2, 3], 1, 1);

        image.Dispose();

        Assert.Throws<ObjectDisposedException>(
            () => _ = image.PngBytes);
    }
}
