using LightTranslate.Core.Geometry;
using LightTranslate.Core.Ocr;

namespace LightTranslate.App;

internal sealed class OcrCaptureController : IDisposable
{
    private readonly IOcrService _ocrService;
    private readonly SelectionTranslationController _translationController;
    private readonly ScreenRegionSelector _regionSelector = new();
    private readonly ScreenCaptureService _screenCapture = new();
    private CancellationTokenSource? _cancellation;
    private long _operationVersion;

    internal OcrCaptureController(
        IOcrService ocrService,
        SelectionTranslationController translationController)
    {
        _ocrService = ocrService;
        _translationController = translationController;
        _translationController.Dismissed += OnTransientsDismissed;
    }

    internal OcrServiceStatus Status => _ocrService.Status;

    internal async void StartCapture()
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
            _translationController.ShowOcrLoading(anchor);

            using var image = _screenCapture.Capture(selection.Value);
            TechnicalDiagnostics.Write(
                "ocr_image_captured",
                new { byteLength = image.PngBytes.Length });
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
            _translationController.TranslateOcrText(
                result.Text,
                anchor);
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
                _translationController.ShowOcrError(
                    GetCursorAnchor(),
                    exception.UserMessage);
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
