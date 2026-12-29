using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace LightTranslate.App;

public partial class MainWindow
{
    // 只检索 UI 标签，不查看任何输入值或模型凭据。
    private IEnumerable<(string Label, string Keywords, FrameworkElement Control)> SettingsIndex()
    {
        yield return ("翻译模型配置", "新建 配置名称 多套 账户", ProfileComboBox);
        yield return ("翻译语境", "医学 领域 术语 研究 学科", DomainBox);
        yield return ("专业精校", "精校模型 复核 校对", UseReviewer);
        yield return ("API 密钥", "key 令牌 api 接口", ApiKeyBox);
        yield return ("服务地址", "Base URL 接口", BaseUrlBox);
        yield return ("模型名称", "model 模型名", ModelBox);
        yield return ("思考模式", "thinking 深度思考", ThinkingModeComboBox);
        yield return ("推理强度", "reasoning 思考程度", ReasoningEffortComboBox);
        yield return ("测试连接", "连接测试 调试", TestButton);
        yield return ("全局划词", "开关 取词 鼠标", SelectionEnabledCheckBox);
        yield return ("划词工具栏", "图标 显示方式 取词", PresentationBox);
        yield return ("划词快捷键", "选区直译 快捷键", SelectionHotkeyBox);
        yield return ("中文划词", "中译英 反向", ChineseSelectionBox);
        yield return ("整理 PDF 断行", "划词 换行", CleanSelectionBox);
        yield return ("本机生词与术语", "词典 速查 词库", LocalWordBox);
        yield return ("软件禁用名单", "排除 黑名单 应用 划词 隐私", DisabledApplicationsBox);
        yield return ("截图快捷键", "识别 OCR 屏幕 截图翻译", OcrHotkeyComboBox);
        yield return ("中译英快捷键", "中文 英文 写作", EnglishHotkeyComboBox);
        yield return ("公式识别模型", "LaTeX 视觉模型", SeparateLatexProfileCheckBox);
        yield return ("允许发送截图", "LaTeX 识别 隐私 校对", LatexScreenshotCheckBox);
        yield return ("文档翻译快捷键", "版式 对照", DocumentHotkeyBox);
        yield return ("文档阅读模式", "原文 译文 版式 双语", DocumentViewModeComboBox);
        yield return ("导出格式", "PDF Markdown 文档", DocumentExportFormatComboBox);
        yield return ("双语排版", "导出 PDF 对照文档 布局", DocumentDualLayoutComboBox);
        yield return ("翻译引擎", "BabelDOC 文档 版式", DocumentEngineComboBox);
        yield return ("跟随系统主题", "深色 颜色 外观 夜间", FollowThemeCheckBox);
        yield return ("开机自启", "Windows 启动 登录", StartupCheckBox);
        yield return ("翻译卡片尺寸", "大小 记住窗口", RememberCardSizeCheckBox);
    }

    private void SearchSettings_Changed(object sender, TextChangedEventArgs args)
    {
        if (SearchOptions is null) return;
        var words = SearchSettings.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        SearchOptions.Children.Clear();
        SearchHelp.Visibility = SearchSettings.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearOption.Visibility = SearchSettings.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        NavigationOptions.Visibility = words.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchOptions.Visibility = words.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (words.Length == 0) return;
        foreach (var (label, keywords, control) in SettingsIndex())
        {
            if (!words.All(t => (label + " " + keywords).Contains(t, StringComparison.OrdinalIgnoreCase))) continue;
            var hit = new Button
            {
                Content = label, Style = (Style)FindResource("Tool"), HorizontalContentAlignment = HorizontalAlignment.Left,
                MinHeight = 38, Margin = new Thickness(0, 1, 0, 1)
            };
            hit.Click += (_, _) =>
            {
                var y = control.TranslatePoint(new System.Windows.Point(), Groups).Y;
                SettingsScroll.ScrollToVerticalOffset(Math.Max(0, y - 60));
                if (control.IsEnabled) control.Focus();
            };
            SearchOptions.Children.Add(hit);
        }
        if (SearchOptions.Children.Count == 0)
            SearchOptions.Children.Add(new TextBlock { Text = "未找到相关设置", Style = (Style)FindResource("Quiet"), Margin = new Thickness(11) });
    }

    private void ClearOption_Click(object sender, RoutedEventArgs args)
    {
        SearchSettings.Clear();
        SearchSettings.Focus();
    }

    private void Settings_PreviewKey(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchSettings.Focus();
            SearchSettings.SelectAll();
            args.Handled = true;
        }
        else if (args.Key == Key.Escape && SearchSettings.Text.Length > 0)
        {
            SearchSettings.Clear();
            args.Handled = true;
        }
        else if (args.Key == Key.Enter && SearchSettings.IsKeyboardFocused &&
                 SearchOptions.Children.OfType<Button>().FirstOrDefault() is { } first)
        {
            first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            args.Handled = true;
        }
    }
}
