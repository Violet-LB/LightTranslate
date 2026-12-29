using System.Security.Cryptography;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Ocr;

namespace LightTranslate.App;

internal sealed class OcrCaptureController : IDisposable
{
    private readonly IOcrService _ocrService;
    private readonly SelectionTranslationController _translationController;
    private readonly Func<bool> _sendScreenshot;
    private readonly ScreenRegionSelector _regionSelector = new();
    private readonly ScreenCaptureService _screenCapture = new();
    private CancellationTokenSource? _cancellation;
    private long _operationVersion;

    internal OcrCaptureController(
        IOcrService ocrService,
        SelectionTranslationController translationController,
        Func<bool> sendScreenshot)
    {
        _ocrService = ocrService;
        _translationController = translationController;
        _sendScreenshot = sendScreenshot;
        _translationController.Dismissed += OnTransientsDismissed;
    }

    internal OcrServiceStatus Status => _ocrService.Status;

    internal void StartCapture() => Capture(extractOnly: false);
    internal void ExtractOnly() => Capture(extractOnly: true);

    private async void Capture(bool extractOnly)
    {
        TechnicalDiagnostics.Write("ocr_capture_started");
        _translationController.BeginOcrSelection();
        var (version, cancellationToken) = BeginOperation();

        if (!_ocrService.Status.IsAvailable)
        {
            var anchor = GetCursorAnchor();
            _translationController.ShowOcrError(
                anchor,
                "OCR 引擎不可用。");
            FinishOperation(version);
            return;
        }

        // 视觉模式下要留着给「转 LaTeX」用。开关关闭时它恒为 null——这是隐私
        // 开关的落地点，不是 UI 提示：截图字节根本不会被复制，也就不存在被
        // 送出的路径，无论下游代码怎么写。
        byte[]? payload = null;
        var screenshotWillBeSent = !extractOnly && _sendScreenshot();

        try
        {
            var selection = await _regionSelector.SelectAsync();
            if (selection is null ||
                version != _operationVersion)
            {
                TechnicalDiagnostics.Write(
                    "ocr_region_cancelled");
                return;
            }

            TechnicalDiagnostics.Write(
                "ocr_region_selected",
                new
                {
                    width = selection.Value.Width,
                    height = selection.Value.Height
                });
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(80, cancellationToken);
            TechnicalDiagnostics.Write("ocr_capture_ready");
            var anchor = new ScreenPoint(
                selection.Value.Right,
                selection.Value.Bottom);
            _translationController.ShowOcrLoading(
                anchor,
                screenshotWillBeSent);

            using var image = _screenCapture.Capture(selection.Value);
            TechnicalDiagnostics.Write(
                "ocr_image_captured",
                new { byteLength = image.PngBytes.Length });

            // 复制必须发生在 using 作用域之内：OcrImage.Dispose 会把 PngBytes
            // 指向的同一块数组清零，事后再读只会拿到一片 0x00（base64 出来还是
            // 个合法 PNG，不报错）。
            if (screenshotWillBeSent)
            {
                payload = image.PngBytes.ToArray();
            }

            var result = await _ocrService.RecognizeAsync(
                image,
                cancellationToken);
            if (version != _operationVersion)
            {
                return;
            }

            TechnicalDiagnostics.Write(
                "ocr_completed",
                new
                {
                    engine = result.Engine.ToString(),
                    length = result.Text.Length
                });
            FinishOperation(version);
            if (extractOnly || Core.Selection.QuickSelection.IsSensitive(result.Text))
            {
                _translationController.ShowLocalExtraction(result.Text, anchor);
                return;
            }
            _translationController.TranslateOcrText(
                result.Text,
                anchor,
                payload);
            payload = null; // 所有权移交给卡片
        }
        catch (OperationCanceledException)
        {
            TechnicalDiagnostics.Write(
                "ocr_cancelled",
                new
                {
                    requestedVersion = version,
                    currentVersion = _operationVersion
                });
        }
        catch (OcrException exception)
        {
            if (version == _operationVersion)
            {
                // 视觉模式下「识别成功但没有英文」意味着这块区域大概率是公式，
                // 那不是失败：开一张只有「转 LaTeX」的卡片。
                // 注意 CaptureTooSmall 是另一回事——那是根本没截到东西。
                if (payload is not null &&
                    exception.Kind == OcrFailureKind.NoEnglishText)
                {
                    _translationController.ShowOcrLatexOnly(
                        GetCursorAnchor(),
                        payload);
                    payload = null; // 所有权移交给卡片
                }
                else
                {
                    _translationController.ShowOcrError(
                        GetCursorAnchor(),
                        exception.UserMessage);
                }
            }

            TechnicalDiagnostics.Write(
                "ocr_failed",
                new { kind = exception.Kind.ToString() });
        }
        catch (Exception)
        {
            if (version == _operationVersion)
            {
                _translationController.ShowOcrError(
                    GetCursorAnchor(),
                    "OCR 识别失败，请重试。");
            }

            TechnicalDiagnostics.Write(
                "ocr_failed",
                new { kind = "unexpected_error" });
        }
        finally
        {
            // 取消、版本失效等没走到移交的路径，在这里兜底清零。
            if (payload is not null)
            {
                CryptographicOperations.ZeroMemory(payload);
            }

            FinishOperation(version);
        }
    }

    public void Dispose()
    {
        _translationController.Dismissed -= OnTransientsDismissed;
        _operationVersion++;
        _cancellation?.Cancel();
        _cancellation?.Dispose();
        _cancellation = null;
        _regionSelector.Cancel();
        _translationController.EndOcrSelection();
        if (_ocrService is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    private void OnTransientsDismissed(object? sender, EventArgs e)
    {
        TechnicalDiagnostics.Write(
            "ocr_transients_dismissed",
            new { hasOperation = _cancellation is not null });
        _cancellation?.Cancel();
        _regionSelector.Cancel();
    }

    private (long Version, CancellationToken Token) BeginOperation()
    {
        _operationVersion++;
        _cancellation?.Cancel();
        _cancellation?.Dispose();
        _cancellation = new CancellationTokenSource();
        return (_operationVersion, _cancellation.Token);
    }

    private void FinishOperation(long version)
    {
        if (version != _operationVersion)
        {
            return;
        }

        _cancellation?.Dispose();
        _cancellation = null;
        _translationController.EndOcrSelection();
    }

    private static ScreenPoint GetCursorAnchor()
    {
        var position = System.Windows.Forms.Cursor.Position;
        return new ScreenPoint(position.X, position.Y);
    }
}
