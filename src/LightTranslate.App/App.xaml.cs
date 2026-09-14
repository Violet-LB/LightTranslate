using System.Net.Http;
using System.IO;
using System.Windows;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Input;
using LightTranslate.Core.Ocr;
using LightTranslate.Infrastructure.Ocr;
using LightTranslate.Infrastructure.Selection;
using LightTranslate.Infrastructure.Settings;
using LightTranslate.Infrastructure.Storage;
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
                ShowVocabularyBook,
                ShowSettings,
                () => _snapshot.Settings.LatexSendScreenshot,
                () => new RememberedCardSize(
                    _snapshot.Settings.RememberCardSize,
                    _snapshot.Settings.CardSize),
                OnCardResized);
            _selectionController.SetDisabledApplications(
                _snapshot.Settings.DisabledApplications);
            _selectionController.Start();
            _selectionController.SetEnabled(
                _snapshot.Settings.IsSelectionEnabled);
            _ocrController = new OcrCaptureController(
                ocrService,
                _selectionController,
                () => _snapshot.Settings.LatexSendScreenshot);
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

    // 拖动结束才写一次盘。开关关闭时直接返回，不在用户没启用这个功能的情况下
    // 偷偷攒一个尺寸——否则日后一打开开关，会突然套用一次他早已忘记的拖拽。
    private void OnCardResized(ScreenSize size)
    {
        if (!_snapshot.Settings.RememberCardSize || _isExiting)
        {
            return;
        }

        var sanitized = CardSizePolicy.Sanitize(size);
        if (sanitized is null ||
            sanitized == _snapshot.Settings.CardSize)
        {
            return;
        }

        _snapshot = _snapshot with
        {
            Settings = _snapshot.Settings with
            {
                CardSize = sanitized
            }
        };
        // 设置窗开着时它手里那份快照是旧的，而 SaveAndCloseAsync 是拿
        // _snapshot.Settings 打底再覆盖本页字段的——不同步的话，用户随后
        // 点「保存设置」会把刚拖出来的尺寸覆盖回旧值。
        _settingsWindow?.SyncCardSize(sanitized);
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
            // 原生 IO 文案是英文且带绝对路径，不能直接弹给用户。
            var message = exception switch
            {
                StorageWriteRefusedException refused => refused.Message,
                IOException or UnauthorizedAccessException =>
                    "无法写入设置文件，请检查文件权限或磁盘是否可写。",
                _ => "无法保存设置，请稍后重试。"
            };
            _trayIcon?.ShowMessage("设置保存失败", message);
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

    /// <summary>
    /// 下拉框关闭时拦下滚轮，并转交给外层滚动区。
    /// WPF 的 ComboBox 在曾经获得键盘焦点后会一直响应滚轮换项，而设置页里
    /// 「换项」并不是无害的：ProfileComboBox 会重建整个表单并取消进行中的连接
    /// 测试，InstalledApplicationsComboBox 会把光标经过的程序直接写进软件禁用
    /// 名单。用户在滚动页面时并不期望发生这些，而且每次换项都要重建表单，
    /// 表现为明显卡顿。下拉展开时滚轮仍用于滚动列表。
    /// </summary>
    private void ComboBox_OnPreviewMouseWheel(
        object sender,
        System.Windows.Input.MouseWheelEventArgs e)
    {
        if (sender is not System.Windows.Controls.ComboBox comboBox ||
            comboBox.IsDropDownOpen)
        {
            return;
        }

        e.Handled = true;

        // 预览事件被标记处理后，冒泡的 MouseWheel 不会再发出，滚动区因此收不到
        // 这一次滚动。手动向上转发一次，页面才会跟着滚。
        var forwarded = new System.Windows.Input.MouseWheelEventArgs(
            e.MouseDevice,
            e.Timestamp,
            e.Delta)
        {
            RoutedEvent = System.Windows.UIElement.MouseWheelEvent
        };
        if (FindScrollableAncestor(comboBox) is { } ancestor)
        {
            ancestor.RaiseEvent(forwarded);
        }
    }

    private static System.Windows.UIElement? FindScrollableAncestor(
        System.Windows.DependencyObject element)
    {
        var current = System.Windows.Media.VisualTreeHelper.GetParent(element);
        while (current is not null)
        {
            if (current is System.Windows.UIElement uiElement)
            {
                return uiElement;
            }

            current = System.Windows.Media.VisualTreeHelper.GetParent(current);
        }

        return null;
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
