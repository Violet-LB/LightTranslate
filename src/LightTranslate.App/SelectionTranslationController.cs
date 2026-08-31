using LightTranslate.Core.Geometry;
using LightTranslate.Core.Ocr;
using LightTranslate.Core.Selection;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
using LightTranslate.Core.Vocabulary;
using LightTranslate.Infrastructure.Input;
using LightTranslate.Infrastructure.Selection;
using LightTranslate.Infrastructure.Translation;
using LightTranslate.Infrastructure.Vocabulary;

namespace LightTranslate.App;

internal sealed class SelectionTranslationController : IDisposable
{
    private const long MaximumQueuedInputAgeMilliseconds = 1500;

    private readonly LowLevelMouseHook _mouseHook = new();
    private readonly LowLevelEscapeHook _escapeHook = new();
    private readonly ForegroundWindowWatcher _foregroundWatcher = new();
    private readonly WindowProcessService _windows = new();
    private readonly SelectionCaptureService _selectionCapture;
    private readonly IOcrService _ocrService;
    private readonly ScreenCaptureService _screenCapture = new();
    private readonly SelectionIconWindow _selectionIcon = new();
    private readonly TranslationCardWindow _translationCard;
    private readonly ITranslationService _translationService;
    private readonly Func<TranslationServiceOptions> _optionsProvider;
    private readonly VocabularyBookService _vocabularyBook;
    private readonly Action _openVocabularyBook;
    private readonly SelectionGestureTracker _gestureTracker = new(
        System.Windows.Forms.SystemInformation.DoubleClickTime,
        System.Windows.Forms.SystemInformation.DoubleClickSize.Width,
        System.Windows.Forms.SystemInformation.DoubleClickSize.Height);

    private CancellationTokenSource? _operationCancellation;
    private SelectionReadResult? _currentSelection;
    private ScreenPoint _currentAnchor;
    private string? _lastSelectionFingerprint;
    private long _operationVersion;
    private SelectionAppPolicy _appPolicy = new([]);
    private bool _isEnabled;
    private bool _isStarted;
    private bool _isOcrCaptureActive;

    internal SelectionTranslationController(
        ITranslationService translationService,
        Func<TranslationServiceOptions> optionsProvider,
        IOcrService ocrService,
        VocabularyBookService vocabularyBook,
        Action openVocabularyBook)
    {
        _translationService = translationService;
        _optionsProvider = optionsProvider;
        _ocrService = ocrService;
        _vocabularyBook = vocabularyBook;
        _openVocabularyBook = openVocabularyBook;
        _translationCard = new TranslationCardWindow();
        _selectionCapture = new SelectionCaptureService(
            _windows,
            new UiAutomationSelectionReader(),
            new ClipboardSelectionReader(
                processName =>
                    _appPolicy.RequiresClipboardStabilization(
                        processName)),
            processName => _appPolicy.IsAllowed(processName),
            processName =>
                _appPolicy.CanUseUiAutomation(processName),
            processName =>
                _appPolicy.CanUseClipboardFallback(processName));

        _mouseHook.MouseEvent += OnGlobalMouseEvent;
        _escapeHook.EscapePressed += OnEscapePressed;
        _foregroundWatcher.ForegroundChanged += OnForegroundChanged;
        _selectionIcon.TranslationRequested += OnTranslationRequested;
        _translationCard.CloseRequested += OnCardCloseRequested;
        _translationCard.CancelRequested += OnCardCancelRequested;
        _translationCard.RetryRequested += OnCardRetryRequested;
        _translationCard.VocabularyAddRequested +=
            OnVocabularyAddRequested;
        _translationCard.VocabularyBookRequested +=
            OnVocabularyBookRequested;
        _vocabularyBook.Changed += OnVocabularyBookChanged;
        RefreshVocabularyCard();
    }

    internal event EventHandler? Dismissed;

    internal void Start()
    {
        if (_isStarted)
        {
            return;
        }

        _mouseHook.Start();
        _escapeHook.Start();
        _foregroundWatcher.Start();
        _isStarted = true;
        TechnicalDiagnostics.Write("listener_started");
    }

    internal void SetEnabled(bool enabled)
    {
        _isEnabled = enabled;
        if (!enabled)
        {
            _gestureTracker.Reset();
            CancelAndHideTransientWindows();
        }
    }

    internal void SetDisabledApplications(
        IEnumerable<string>? applications)
    {
        _appPolicy = new SelectionAppPolicy(applications);
        var foreground = _windows.GetForegroundWindow();
        if (foreground is not null &&
            !_appPolicy.IsAllowed(foreground.ProcessName))
        {
            _gestureTracker.Reset();
            CancelAndHideTransientWindows();
        }
    }

    internal void BeginOcrSelection()
    {
        CancelAndHideTransientWindows();
        _isOcrCaptureActive = true;
    }

    internal void EndOcrSelection() =>
        _isOcrCaptureActive = false;

    internal void ShowOcrLoading(ScreenPoint anchor)
    {
        _currentAnchor = anchor;
        _translationCard.ShowOcrLoadingNear(anchor);
    }

    internal void ShowOcrError(ScreenPoint anchor, string message)
    {
        _currentAnchor = anchor;
        _translationCard.ShowOcrLoadingNear(anchor);
        _translationCard.ShowError(message, canRetry: false);
    }

    internal void TranslateOcrText(string text, ScreenPoint anchor)
    {
        _currentSelection = SelectionReadResult.Success(
            text,
            bounds: null,
            SelectionCaptureMethod.Ocr);
        _currentAnchor = anchor;
        StartTranslation();
    }

    public void Dispose()
    {
        _vocabularyBook.Changed -= OnVocabularyBookChanged;
        CancelAndHideTransientWindows();
        _selectionIcon.Close();
        _translationCard.Close();
        _foregroundWatcher.Dispose();
        _escapeHook.Dispose();
        _mouseHook.Dispose();
    }

    private void OnGlobalMouseEvent(
        object? sender,
        GlobalMouseEvent mouseEvent)
    {
        if (!_isEnabled)
        {
            return;
        }

        if (Environment.TickCount64 -
            mouseEvent.TimestampMilliseconds >
            MaximumQueuedInputAgeMilliseconds)
        {
            TechnicalDiagnostics.Write(
                "mouse_event_ignored",
                new { reason = "stale" });
            return;
        }

        if (mouseEvent.IsCurrentProcessInteraction)
        {
            TechnicalDiagnostics.Write(
                "mouse_event_ignored",
                new
                {
                    reason = "current_process",
                    kind = mouseEvent.Kind.ToString()
                });
            return;
        }

        if (mouseEvent.Kind == GlobalMouseEventKind.LeftButtonDown)
        {
            CancelAndHideTransientWindows();
            return;
        }

        var foreground = _windows.GetForegroundWindow();
        if (foreground is null)
        {
            TechnicalDiagnostics.Write(
                "selection_gesture_ignored",
                new { reason = "foreground_unavailable" });
            return;
        }

        if (!_appPolicy.IsAllowed(foreground.ProcessName))
        {
            TechnicalDiagnostics.Write(
                "selection_gesture_ignored",
                new
                {
                    reason = "application_disabled",
                    process = foreground.ProcessName
                });
            return;
        }

        if (!_gestureTracker.ShouldCapture(
                mouseEvent.WasDragGesture,
                mouseEvent.Position,
                mouseEvent.TimestampMilliseconds,
                foreground.Handle.ToInt64()))
        {
            TechnicalDiagnostics.Write(
                "selection_gesture_ignored",
                new
                {
                    reason = "single_click",
                    process = foreground.ProcessName
                });
            return;
        }

        TechnicalDiagnostics.Write(
            "selection_gesture_accepted",
            new
            {
                process = foreground.ProcessName,
                gesture = mouseEvent.WasDragGesture
                    ? "drag"
                    : "double_click"
            });
        StartSelectionCapture(
            mouseEvent.PressPosition,
            mouseEvent.Position,
            mouseEvent.WasDragGesture,
            foreground.Handle);
    }

    private async void StartSelectionCapture(
        ScreenPoint pressPoint,
        ScreenPoint releasePoint,
        bool wasDragGesture,
        nint expectedForegroundWindow)
    {
        var (version, cancellationToken) = BeginOperation();

        try
        {
            await Task.Delay(200, cancellationToken);
            var foregroundBeforeCapture =
                _windows.GetForegroundWindow();
            if (foregroundBeforeCapture is null ||
                foregroundBeforeCapture.Handle !=
                expectedForegroundWindow ||
                !_appPolicy.IsAllowed(
                    foregroundBeforeCapture.ProcessName))
            {
                return;
            }

            var result = await _selectionCapture.CaptureAsync(
                releasePoint,
                cancellationToken);

            if (version != _operationVersion || !_isEnabled)
            {
                return;
            }

            if (!result.IsSuccess &&
                wasDragGesture &&
                _appPolicy.CanUseOcrFallback(
                    foregroundBeforeCapture.ProcessName))
            {
                result = await TryCaptureSelectionByOcrAsync(
                    pressPoint,
                    releasePoint,
                    cancellationToken);
            }

            if (!result.IsSuccess)
            {
                TechnicalDiagnostics.Write(
                    "capture_failed",
                    new { reason = result.FailureReason });
                return;
            }

            var foregroundAfterCapture =
                _windows.GetForegroundWindow();
            if (foregroundAfterCapture is null ||
                foregroundAfterCapture.Handle !=
                expectedForegroundWindow)
            {
                return;
            }

            var evaluation = SelectionTextPolicy.Evaluate(result.Text);
            if (!evaluation.ShouldOfferTranslation)
            {
                TechnicalDiagnostics.Write(
                    "selection_rejected",
                    new { reason = evaluation.RejectionReason.ToString() });
                return;
            }

            var foreground = _windows.GetForegroundWindow();
            var fingerprint = $"{foreground?.Handle}:{evaluation.Text}";
            if (_selectionIcon.IsVisible &&
                string.Equals(
                    fingerprint,
                    _lastSelectionFingerprint,
                    StringComparison.Ordinal))
            {
                return;
            }

            _lastSelectionFingerprint = fingerprint;
            _currentSelection = result with { Text = evaluation.Text };
            _currentAnchor = releasePoint;

            _translationCard.Hide();
            _selectionIcon.ShowNear(_currentAnchor);
            TechnicalDiagnostics.Write(
                "selection_captured",
                new
                {
                    length = evaluation.Text.Length,
                    method = result.Method.ToString(),
                    hasBounds = result.Bounds is not null
                });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            TechnicalDiagnostics.Write(
                "capture_failed",
                new
                {
                    reason = "unexpected_error",
                    error = exception.GetType().Name,
                    message = exception.Message
                });
        }
    }

    private async Task<SelectionReadResult>
        TryCaptureSelectionByOcrAsync(
            ScreenPoint pressPoint,
            ScreenPoint releasePoint,
            CancellationToken cancellationToken)
    {
        if (!_ocrService.Status.IsAvailable)
        {
            return SelectionReadResult.Failure(
                "本地 OCR 引擎不可用。");
        }

        var virtualScreen =
            System.Windows.Forms.SystemInformation.VirtualScreen;
        var virtualBounds = new ScreenRect(
            virtualScreen.Left,
            virtualScreen.Top,
            virtualScreen.Width,
            virtualScreen.Height);
        var proposedRegion = SelectionOcrRegionCalculator.Create(
            pressPoint,
            releasePoint);
        var region = SelectionOcrRegionCalculator.Intersect(
            proposedRegion,
            virtualBounds);
        if (region is null)
        {
            return SelectionReadResult.Failure(
                "划词区域太小，无法进行本地识别。");
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var image = _screenCapture.Capture(region.Value);
            var recognition = await _ocrService.RecognizeAsync(
                image,
                cancellationToken);
            TechnicalDiagnostics.Write(
                "selection_ocr_fallback_completed",
                new
                {
                    engine = recognition.Engine.ToString(),
                    length = recognition.Text.Length,
                    width = region.Value.Width,
                    height = region.Value.Height
                });
            return SelectionReadResult.Success(
                recognition.Text,
                region,
                SelectionCaptureMethod.Ocr);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (OcrException exception)
        {
            TechnicalDiagnostics.Write(
                "selection_ocr_fallback_failed",
                new { kind = exception.Kind.ToString() });
            return SelectionReadResult.Failure(
                exception.UserMessage);
        }
        catch (Exception)
        {
            TechnicalDiagnostics.Write(
                "selection_ocr_fallback_failed",
                new { kind = "unexpected_error" });
            return SelectionReadResult.Failure(
                "划词区域本地识别失败。");
        }
    }

    private void OnTranslationRequested(object? sender, EventArgs e) =>
        StartTranslation();

    private async void StartTranslation()
    {
        if (_currentSelection is null)
        {
            return;
        }

        _selectionIcon.Hide();
        var evaluation = SelectionTextPolicy.Evaluate(
            _currentSelection.Text);
        var mode = TranslationModeDetector.Detect(evaluation.Text);
        _translationCard.ShowLoadingNear(_currentAnchor, mode);

        if (evaluation.ExceedsTranslationLimit)
        {
            _translationCard.ShowError(
                "选取内容过长，请缩小范围",
                canRetry: false);
            return;
        }

        var (version, cancellationToken) = BeginOperation();
        var progress = new Progress<string>(partialText =>
        {
            if (version == _operationVersion)
            {
                _translationCard.ShowStreaming(partialText);
            }
        });
        _ = ShowSlowStatusAsync(version, cancellationToken);

        try
        {
            TechnicalDiagnostics.Write(
                "translation_requested",
                new { mode = mode.ToString() });
            var result = await _translationService.TranslateAsync(
                evaluation.Text,
                mode,
                _optionsProvider(),
                progress,
                cancellationToken);
            if (version != _operationVersion)
            {
                return;
            }

            if (result.Word is not null)
            {
                var draft = VocabularyEntryDraft.FromWord(
                    evaluation.Text,
                    result.Word);
                _translationCard.ShowWord(
                    result.Word,
                    draft,
                    _vocabularyBook.ContainsTerm(draft.Term));
            }
            else
            {
                var draft = VocabularyEntryDraft.TryFromPhrase(
                    evaluation.Text,
                    result.Text);
                _translationCard.ShowParagraph(
                    result.Text,
                    draft,
                    draft is not null &&
                    _vocabularyBook.ContainsTerm(draft.Term));
            }

            TechnicalDiagnostics.Write(
                "translation_completed",
                new { mode = mode.ToString() });
        }
        catch (OperationCanceledException)
        {
            if (version == _operationVersion)
            {
                _translationCard.Hide();
            }
        }
        catch (TranslationException exception)
        {
            if (version == _operationVersion)
            {
                _translationCard.ShowError(
                    exception.UserMessage,
                    canRetry: true);
            }

            TechnicalDiagnostics.Write(
                "translation_failed",
                new { kind = exception.Kind.ToString() });
        }
        catch (Exception)
        {
            if (version == _operationVersion)
            {
                _translationCard.ShowError(
                    "翻译失败，请重试。",
                    canRetry: true);
            }

            TechnicalDiagnostics.Write(
                "translation_failed",
                new { kind = "unexpected_error" });
        }
    }

    private async Task ShowSlowStatusAsync(
        long version,
        CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
            if (version == _operationVersion)
            {
                _translationCard.ShowStillTranslating();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void OnEscapePressed(object? sender, EventArgs e) =>
        System.Windows.Application.Current.Dispatcher.BeginInvoke(
            CancelAndHideTransientWindows);

    private void OnForegroundChanged(object? sender, nint window) =>
        System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (_isOcrCaptureActive)
            {
                return;
            }

            _gestureTracker.Reset();
            var foreground = _windows.GetWindowInfo(window);
            if (foreground is null ||
                !_appPolicy.IsAllowed(foreground.ProcessName))
            {
                CancelAndHideTransientWindows();
            }
        });

    private void OnCardCloseRequested(object? sender, EventArgs e) =>
        CancelAndHideTransientWindows();

    private void OnCardCancelRequested(object? sender, EventArgs e) =>
        CancelAndHideTransientWindows();

    private void OnCardRetryRequested(object? sender, EventArgs e) =>
        StartTranslation();

    private async void OnVocabularyAddRequested(
        object? sender,
        VocabularyAddRequestedEventArgs e)
    {
        _translationCard.ShowVocabularySaving(e.Draft);
        try
        {
            await _vocabularyBook.AddOrUpdateAsync(e.Draft);
            _translationCard.ShowVocabularySaved(e.Draft);
        }
        catch (Exception)
        {
            _translationCard.ShowVocabularySaveError(
                e.Draft,
                "生词保存失败，请重试");
        }
    }

    private void OnVocabularyBookRequested(
        object? sender,
        EventArgs e) =>
        _openVocabularyBook();

    private void OnVocabularyBookChanged(
        object? sender,
        EventArgs e) =>
        System.Windows.Application.Current.Dispatcher.BeginInvoke(
            RefreshVocabularyCard);

    private void RefreshVocabularyCard() =>
        _translationCard.SetVocabularyEntries(
            _vocabularyBook.Entries);

    private (long Version, CancellationToken Token) BeginOperation()
    {
        _operationCancellation?.Cancel();
        _operationCancellation?.Dispose();
        _operationCancellation = new CancellationTokenSource();
        _operationVersion++;
        return (_operationVersion, _operationCancellation.Token);
    }

    private void CancelAndHideTransientWindows()
    {
        _operationVersion++;
        _operationCancellation?.Cancel();
        _operationCancellation?.Dispose();
        _operationCancellation = null;
        _selectionIcon.Hide();
        _translationCard.Hide();
        _currentSelection = null;
        Dismissed?.Invoke(this, EventArgs.Empty);
    }
}
