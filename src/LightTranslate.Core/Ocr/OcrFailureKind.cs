namespace LightTranslate.Core.Ocr;

public enum OcrFailureKind
{
    EngineUnavailable,
    NoEnglishText,
    ProtectedCapture,
    RecognitionFailed,

    // 与 NoEnglishText 分开：这是“没截到东西”，不是“截到了但没有英文”。
    // 公式识别会把后者重新解释为“疑似公式区域”，不能把前者一起卷进去。
    CaptureTooSmall
}
