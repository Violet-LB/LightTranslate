using LightTranslate.Core.Ocr;

namespace LightTranslate.Core.Tests.Ocr;

public sealed class OcrImageSizePolicyTests
{
    [Fact]
    public void TryGetUpscaledSize_SmallRegion_DoublesBothDimensions()
    {
        Assert.True(OcrImageSizePolicy.TryGetUpscaledSize(
            300,
            60,
            out var width,
            out var height));

        Assert.Equal(600, width);
        Assert.Equal(120, height);
    }

    [Fact]
    public void TryGetUpscaledSize_ExactlyAtAreaLimit_Doubles()
    {
        // 500 × 400 = 200 000，正好等于上限。
        Assert.True(OcrImageSizePolicy.TryGetUpscaledSize(
            500,
            400,
            out var width,
            out var height));

        Assert.Equal(1000, width);
        Assert.Equal(800, height);
    }

    [Fact]
    public void TryGetUpscaledSize_JustOverAreaLimit_ReturnsFalse() =>
        Assert.False(OcrImageSizePolicy.TryGetUpscaledSize(
            501,
            400,
            out _,
            out _));

    [Fact]
    public void TryGetUpscaledSize_WideThinStripExceedingMaximumDimension_ReturnsFalse()
    {
        // 9000×20 的面积只有 18 万，但放大后宽度 18000 超过
        // OcrEngine.MaxImageDimension，Windows OCR 会直接拒绝。
        Assert.False(OcrImageSizePolicy.TryGetUpscaledSize(
            9000,
            20,
            out _,
            out _));
    }

    [Fact]
    public void TryGetUpscaledSize_TallThinStripExceedingMaximumDimension_ReturnsFalse() =>
        Assert.False(OcrImageSizePolicy.TryGetUpscaledSize(
            20,
            9000,
            out _,
            out _));

    [Theory]
    [InlineData(0, 100)]
    [InlineData(100, 0)]
    [InlineData(-1, 100)]
    [InlineData(100, -1)]
    public void TryGetUpscaledSize_NonPositiveDimension_ReturnsFalse(
        int width,
        int height) =>
        Assert.False(OcrImageSizePolicy.TryGetUpscaledSize(
            width,
            height,
            out _,
            out _));

    [Fact]
    public void TryGetUpscaledSize_Failure_LeavesOutParametersAtZero()
    {
        Assert.False(OcrImageSizePolicy.TryGetUpscaledSize(
            9999,
            9999,
            out var width,
            out var height));

        Assert.Equal(0, width);
        Assert.Equal(0, height);
    }

    [Fact]
    public void TryGetUpscaledSize_LargestUpscalableRegion_StaysUnderMaximumPixelArea()
    {
        Assert.True(OcrImageSizePolicy.TryGetUpscaledSize(
            500,
            400,
            out var width,
            out var height));

        Assert.True(
            (double)width * height <= OcrImageSizePolicy.MaximumPixelArea);
    }

    [Fact]
    public void MaximumUpscaleArea_Scaled_HasHeadroomAgainstMaximumPixelArea()
    {
        // 记录余量：放大面积上限乘上倍数平方后仍远低于像素上限，说明第三条
        // 判断目前不构成约束，日后调高阈值时它才会开始兜底。
        Assert.True(
            OcrImageSizePolicy.MaximumUpscaleArea
                * OcrImageSizePolicy.UpscaleFactor
                * OcrImageSizePolicy.UpscaleFactor
            < OcrImageSizePolicy.MaximumPixelArea);
    }
}
