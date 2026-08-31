using System.Net.Http;
using System.IO;
using System.Windows;
using LightTranslate.Core.Input;
using LightTranslate.Core.Ocr;
using LightTranslate.Infrastructure.Ocr;
using LightTranslate.Infrastructure.Selection;
using LightTranslate.Infrastructure.Settings;
using LightTranslate.Infrastructure.Translation;
using LightTranslate.Infrastructure.Vocabulary;

namespace LightTranslate.App;

public partial class App : System.Windows.Application
{
    private readonly UserSettingsRepository _settingsRepository =
        UserSettingsRepository.CreateDefault();
    private readonly StartupRegistrationService _startupRegistration = new();
    private readonly InstalledApplicationCatalogService
        _installedApplicationCatalog = new();
    private readonly VocabularyBookService _vocabularyBook =
        VocabularyBookService.CreateDefault();
    private readonly HttpClient _httpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    private SingleInstanceCoordinator? _singleInstance;
    private OpenAiCompatibleTranslationService? _translationService;
    private SelectionTranslationController? _selectionController;
    private OcrCaptureController? _ocrController;
    private GlobalHotkeyService? _globalHotkey;
    private TrayIconService? _trayIcon;
    private SettingsSnapshot _snapshot =
        SettingsSnapshot.CreateDefault();
    private MainWindow? _settingsWindow;
    private VocabularyBookWindow? _vocabularyWindow;
    private bool _isExiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new SingleInstanceCoordinator(
            () => Dispatcher.BeginInvoke(ShowSettings));
        if (!_singleInstance.IsPrimaryInstance)
        {
            _singleInstance.SignalPrimaryInstance();
            Shutdown();
            return;
        }

        try
        {
            _snapshot = await _settingsRepository.LoadAsync();
            ThemeManager.SetFollowingSystemTheme(
                _snapshot.Settings.FollowSystemTheme);
            await _vocabularyBook.InitializeAsync();
            _vocabularyBook.Changed += OnVocabularyBookChanged;
            _translationService =
                new OpenAiCompatibleTranslationService(_httpClient);
            var ocrService = new FallbackOcrService(
                new WindowsMediaOcrEngine(),
                new TesseractOcrEngine(
                    Path.Combine(
                        AppContext.BaseDirectory,
                        "tessdata")));
            _selectionController = new SelectionTranslationController(
                _translationService,
                BuildTranslationOptions,
                ocrService,
                _vocabularyBook,
                ShowVocabularyBook);
            _selectionController.SetDisabledApplications(
                _snapshot.Settings.DisabledApplications);
            _selectionController.Start();
            _selectionController.SetEnabled(
                _snapshot.Settings.IsSelectionEnabled);
            _ocrController = new OcrCaptureController(
                ocrService,
                _selectionController);
            _globalHotkey = new GlobalHotkeyService();
            _globalHotkey.Pressed += (_, _) =>
                _ocrController.StartCapture();

            _trayIcon = new TrayIconService(
                _snapshot.Settings.IsSelectionEnabled,
                _snapshot.Settings.OcrHotkey,
                OnSelectionEnabledChanged,
                _ocrController.StartCapture,
                ShowVocabularyBook,
                ShowSettings,
                ExitApplication);
            _trayIcon.SetVocabularyCount(_vocabularyBook.Count);
            ThemeManager.ThemeChanged += OnThemeChanged;
            RegisterOcrHotkey(_snapshot.Settings.OcrHotkey);

            if (!_snapshot.Settings.HasCompletedOnboarding)
            {
                ShowSettings();
            }
        }
        catch (Exception exception)
        {
            System.Windows.MessageBox.Show(
                $"轻译启动失败：{exception.Message}",
                "轻译",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            ExitApplication();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ThemeManager.ThemeChanged -= OnThemeChanged;
        _globalHotkey?.Dispose();
        _vocabularyBook.Changed -= OnVocabularyBookChanged;
        _selectionController?.Dispose();
        _ocrController?.Dispose();
        _trayIcon?.Dispose();
        _singleInstance?.Dispose();
        _httpClient.Dispose();
        base.OnExit(e);
    }

    private TranslationServiceOptions BuildTranslationOptions() =>
        new()
        {
            ApiKey = _snapshot.ApiKey,
            BaseUrl =
                _snapshot.ActiveTranslationProfile.BaseUrl,
            Model =
                _snapshot.ActiveTranslationProfile.Model,
            ThinkingMode =
                _snapshot.ActiveTranslationProfile.ThinkingMode,
            ReasoningEffort =
                _snapshot.ActiveTranslationProfile.ReasoningEffort
        };

    private void ShowSettings()
    {
        if (_isExiting)
        {
            return;
        }

        if (_settingsWindow is { IsVisible: true })
        {
            _settingsWindow.Activate();
            return;
        }

        if (_translationService is null)
        {
            return;
        }

        _settingsWindow = new MainWindow(
            _snapshot,
            _settingsRepository,
            _startupRegistration,
            _translationService,
            _ocrController?.Status ??
            new OcrServiceStatus(
                OcrEngineKind.Unavailable,
                false,
                "OCR 引擎不可用"),
            _installedApplicationCatalog.Discover());
        _settingsWindow.SettingsSaved += OnSettingsSaved;
        _settingsWindow.OcrRequested += (_, _) =>
            Dispatcher.BeginInvoke(
                () => _ocrController?.StartCapture());
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void ShowVocabularyBook()
    {
        if (_isExiting)
        {
            return;
        }

        if (_vocabularyWindow is { IsVisible: true })
        {
            _vocabularyWindow.Activate();
            return;
        }

        _vocabularyWindow = new VocabularyBookWindow(
            _vocabularyBook);
        _vocabularyWindow.Closed += (_, _) =>
            _vocabularyWindow = null;
        _vocabularyWindow.Show();
        _vocabularyWindow.Activate();
    }

    private void OnVocabularyBookChanged(
        object? sender,
        EventArgs e) =>
        Dispatcher.BeginInvoke(
            () => _trayIcon?.SetVocabularyCount(
                _vocabularyBook.Count));

    private void OnSettingsSaved(
        object? sender,
        SettingsSnapshot snapshot)
    {
        var previousHotkey = _snapshot.Settings.OcrHotkey;
        _snapshot = snapshot;
        ThemeManager.SetFollowingSystemTheme(
            snapshot.Settings.FollowSystemTheme);
        _trayIcon?.SetTheme(ThemeManager.IsDark);
        _selectionController?.SetEnabled(
            snapshot.Settings.IsSelectionEnabled);
        _selectionController?.SetDisabledApplications(
            snapshot.Settings.DisabledApplications);
        _trayIcon?.SetSelectionEnabled(
            snapshot.Settings.IsSelectionEnabled);
        if (!RegisterOcrHotkey(snapshot.Settings.OcrHotkey))
        {
            _snapshot = snapshot with
            {
                Settings = snapshot.Settings with
                {
                    OcrHotkey = previousHotkey
                }
            };
            _ = PersistTraySettingAsync(_snapshot);
        }

        _trayIcon?.SetOcrHotkey(
            _snapshot.Settings.OcrHotkey);
    }

    private void OnThemeChanged() =>
        _trayIcon?.SetTheme(ThemeManager.IsDark);

    private void OnSelectionEnabledChanged(bool enabled)
    {
        _snapshot = _snapshot with
        {
            Settings = _snapshot.Settings with
            {
                IsSelectionEnabled = enabled
            }
        };
        _selectionController?.SetEnabled(enabled);
        _ = PersistTraySettingAsync(_snapshot);
    }

    private async Task PersistTraySettingAsync(SettingsSnapshot snapshot)
    {
        try
        {
            await _settingsRepository.SaveAsync(snapshot);
        }
        catch (Exception exception)
        {
            _trayIcon?.ShowMessage(
                "设置保存失败",
                exception.Message);
        }
    }

    private bool RegisterOcrHotkey(string hotkeyText)
    {
        if (_globalHotkey is null)
        {
            return false;
        }

        if (!HotkeyGestureParser.TryParse(
                hotkeyText,
                out var gesture))
        {
            _trayIcon?.ShowMessage(
                "OCR 快捷键",
                "OCR 快捷键格式无效。");
            return false;
        }

        if (!_globalHotkey.TryRegister(
                gesture!,
                out var errorMessage))
        {
            _trayIcon?.ShowMessage(
                "OCR 快捷键",
                errorMessage ?? "快捷键注册失败。");
            return false;
        }

        return true;
    }

    private void ExitApplication()
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;
        _settingsWindow?.Close();
        _vocabularyWindow?.Close();
        Shutdown();
    }
}
