using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Xml.Linq;
using LightTranslate.App;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Ocr;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
using LightTranslate.Infrastructure.Translation;
using LightTranslate.Infrastructure.Settings;
using LightTranslate.Infrastructure.Vocabulary;
using LightTranslate.Tests.Fixtures;

internal static class Program
{
    private const string Source = "The estimator is unbiased under the stated assumptions [12].\n\nWe obtain $E[\\hat{y}_i] = y_i$. This does not imply causation.";
    private const string Translation = "在所述假设下，估计量 $\\hat{y}_i$ 是无偏的 [12]。\n\n梯度可写为：\n$$\\frac{\\partial \\mathcal{L}}{\\partial \\theta} = \\sum_{i=1}^{n}\\frac{x_i-y_i}{\\sqrt{1+x_i^2}}$$\n这并不意味着因果关系。";
    private const string Latex = "矩阵与分段函数：\n$$A=\\begin{bmatrix}a&b\\\\c&d\\end{bmatrix}$$\n$$f(x)=\\begin{cases}x^2 & x \\ge 0\\\\-x & x<0\\end{cases}$$";
    private static int _checks;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var resources = XDocument.Load("src/LightTranslate.App/App.xaml").Root!
            .Element(ns + "Application.Resources")!.Elements().Single();
        resources.SetAttributeValue(XNamespace.Xmlns + "x", "http://schemas.microsoft.com/winfx/2006/xaml");
        resources.Descendants(ns + "EventSetter").Remove();
        foreach (var dictionary in resources.Descendants(ns + "ResourceDictionary"))
        {
            if (dictionary.Attribute("Source") is { } source)
                source.Value = "/LightTranslate;component/" + source.Value;
        }
        app.Resources = (ResourceDictionary)XamlReader.Parse(resources.ToString());
        try
        {
            // 单独运行的注册检查。没有订阅取词事件，不发送按键，不接触剪贴板。
            if (args.Contains("--native-bindings"))
            {
                using (var mouse = new LightTranslate.Infrastructure.Input.LowLevelMouseHook())
                using (var keyboard = new LightTranslate.Infrastructure.Input.LowLevelEscapeHook())
                using (var foreground = new LightTranslate.Infrastructure.Input.ForegroundWindowWatcher())
                using (var shortcut = new GlobalHotkeyService())
                {
                    mouse.Start();
                    keyboard.Start();
                    foreground.Start();
                    Check(LightTranslate.Core.Input.HotkeyGestureParser.TryParseDocumentHotkey(
                        ApplicationSettings.DefaultSelectionHotkey, out var key), "解析直译组合键");
                    Check(shortcut.TryRegister(key!, out var message), message ?? "注册直译快捷键");
                    shortcut.Unregister();
                    Check(shortcut.TryRegister(key!, out message), message ?? "释放后再次注册快捷键");
                }
                Console.WriteLine("鼠标、Esc 与前台窗口监听注册和释放成功，直译快捷键注册、释放及重新注册成功。");
                app.Shutdown();
                return 0;
            }
            if (Array.IndexOf(args, "--margin-soak") is var soak && soak >= 0)
            {
                MarginEndurance.Run(Check, Pump, ApplyTheme, int.Parse(args[soak + 1]));
                return 0;
            }
            if (args.Contains("--studio-layout"))
            {
                MarginLayoutChecks.Run(Check, Pump, ApplyTheme);
                return 0;
            }
            if (args.Contains("--clipboard-format-only"))
            {
                MarginClipboardChecks.Run(Check);
                Console.WriteLine($"跨进程图片格式共通过 {_checks} 项检查。");
                return 0;
            }
            if (args.Contains("--studio-only"))
            {
                MarginStudioChecks.Run(Check, Pump, ApplyTheme);
                Console.WriteLine($"图文页边译注与公式共通过 {_checks} 项检查。");
                return 0;
            }
            if (args.Contains("--stream-math"))
            {
                ApplyTheme(false);
                MathStreamChecks.Run(Check, Pump);
                return 0;
            }
            if (args.Contains("--formula-probe"))
            {
                ApplyTheme(false);
                FormulaDiagnostics.Run(Check, Pump);
                Console.WriteLine($"公式排版与复制共通过 {_checks} 项检查。");
                return 0;
            }
            if (args.Contains("--methods-only"))
            {
                MethodChecks.Run(Check, Pump, ApplyTheme);
                Console.WriteLine($"方法与手写笔记：{_checks} 项检查通过。");
                return 0;
            }
            if (args.Contains("--word-positions"))
            {
                PaperWordChecks.Run(Check,Pump,ApplyTheme);
                return 0;
            }
            if (args.Contains("--selection-only"))
            {
                SelectionChecks.Run(Check,Pump,ApplyTheme);
                Console.WriteLine($"原页选文：{_checks} 项检查通过。");
                return 0;
            }
            if (args.Contains("--margins-only") || args.Contains("--inspect-pdf"))
            {
                MarginChecks.Run(Check,Pump,ApplyTheme,args.Contains("--inspect-pdf"));
                Console.WriteLine($"页边译注：{_checks} 项检查通过，未请求外部模型。");
                return 0;
            }
            if (!args.Contains("--workspace-only") && !args.Contains("--quick-only"))
            {
                RunChecks();
                ChineseToEnglishChecks.Run(Check, Pump, ApplyTheme, Capture);
            }
            if (!args.Contains("--quick-only"))
            {
                ReadingWorkspaceChecks.Run(Check, Pump, ApplyTheme);
                MarginChecks.Run(Check,Pump,ApplyTheme,false);
                MarginStudioChecks.Run(Check, Pump, ApplyTheme);
                FormulaDiagnostics.Run(Check, Pump);
                SelectionChecks.Run(Check,Pump,ApplyTheme);
                MathStreamChecks.Run(Check, Pump);
                MarginClipboardChecks.Run(Check);
                MethodChecks.Run(Check, Pump, ApplyTheme);
            }
            if (!args.Contains("--workspace-only")) GlobalReadingChecks.Run(Check, Pump, ApplyTheme);
            Console.WriteLine($"科研阅读窗口回归：{_checks} 项检查通过；未调用外部 API、未注册全局钩子。");
            if (args.Contains("--preview"))
            {
                var card = CreateCard();
                card.ShowLoadingNear(new ScreenPoint(120, 100), TranslationMode.Paragraph);
                card.SetSource(Source, false);
                card.SetLatexSource(Source, null);
                card.ShowParagraph(Translation);
                Pump();
                card.ShowLatexLoading("视觉模型（本地演示）");
                card.ShowLatex(Latex);
                card.Width = 520;
                card.Height = 760;
                var content = card.Content;
                card.Content = null;
                card.Hide();
                var preview = new Window
                {
                    Title = "轻译科研阅读预览（本地测试）",
                    Width = 560,
                    Height = 830,
                    Content = content,
                    Background = Brushes.White
                };
                preview.Closed += (_, _) =>
                {
                    card.Close();
                    app.Shutdown();
                    Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                };
                preview.Show();
                Dispatcher.Run();
            }
            else app.Shutdown();
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            app.Shutdown();
            return 1;
        }
    }

    private static void RunChecks()
    {
        var service = new FakeTranslationService { FailTranslation = true };
        using var controller = new SelectionTranslationController(service,
            () => new TranslationServiceOptions { Model = "text-model", ApiKey = "test-text-key" },
            () => new TranslationServiceOptions { Model = "vision-model", ApiKey = "test-vision-key" },
            new FakeOcr(), VocabularyBookService.CreateDefault(), () => { }, () => { },
            () => true, () => new RememberedCardSize(false, null), _ => { });
        var png = File.ReadAllBytes("tests/assets/ocr-test.png");
        controller.TranslateOcrText(Source, new ScreenPoint(120, 100), png);
        Pump();
        var card = Application.Current.Windows.OfType<TranslationCardWindow>().Single();
        Check(card.SourceText == Source && card.SourceIsOcr, "保留 OCR 原文");
        Check(Find<MathTextView>(card, "ResultText").Text == "部分译文", "断流保留已生成内容");
        Check(Find<TextBlock>(card, "TranslationNoticeText").Visibility == Visibility.Visible,
            "明确标记未完成");
        Check(card.FindName("SourceExpander") is null, "卡片不展示原文");
        service.FailTranslation = false;
        Click(card, "RetryButton");
        Pump();
        Check(Find<MathTextView>(card, "ResultText").Text == Translation, "重试完成且迟到进度不能覆盖结果");
        Check(Find<MathTextView>(card, "ResultText").RenderedFormulaCount == 2,
            "译文渲染行内上下标、分数、求和与根号");
        Check(Find<TextBlock>(card, "StatusText").Text == "翻译完成", "结束状态稳定");
        Check(png.Any(value => value != 0), "重试仍保留原截图");
        Check(Find<TextBlock>(card, "TranslationNoticeText").Visibility == Visibility.Collapsed,
            "重试清除旧错误提示");
        Click(card, "LatexButton");
        Pump();
        Check(service.LatexModel == "vision-model" && service.LatexKey == "test-vision-key",
            "公式使用独立模型及对应凭据");
        Check(service.ImageLength == png.Length, "公式请求沿用重试前截图");
        Check(Find<MathTextView>(card, "LatexText").Text == Latex, "公式结果显示");
        Check(Find<MathTextView>(card, "LatexText").RenderedFormulaCount == 2,
            "渲染矩阵和分段函数");
        Check(Find<Button>(card, "NoteCopyButton").Visibility == Visibility.Visible,
            "科研笔记复制可用");
        LightTranslate.Core.Reading.ReadingSnapshot? opened = null;
        controller.ReadingRequested += value => opened = value;
        Click(card, "OpenReading");
        Check(opened?.Layout.Blocks.Single().Text == Source &&
            opened.Layout.Blocks.Single().Translation == Translation &&
            opened.Notes.Single().Comment.Contains(Latex, StringComparison.Ordinal),
            "从 OCR 卡片把原文、已有译文与公式送入研读台");
        card.ShowLatex(string.Join("\n", Enumerable.Repeat(Latex, 20)));
        Pump();
        var defaultCopy = Find<Button>(card, "CopyButton");
        var defaultPoint = defaultCopy.TranslatePoint(new Point(), card);
        Check(defaultPoint.Y + defaultCopy.ActualHeight <= card.ActualHeight,
            "长公式在默认高度下不挤出操作按钮");
        service.HangLatex = true;
        Click(card, "LatexButton");
        Pump();
        Check(!Find<Button>(card, "LatexButton").IsEnabled, "转换期间防止重复请求");
        Click(card, "LatexCancelButton");
        Pump();
        Check(Find<Button>(card, "LatexButton").IsEnabled, "取消后可重试");
        service.HangLatex = false;
        Click(card, "LatexButton");
        Pump();
        foreach (var dark in new[] { false, true })
        {
            ApplyTheme(dark);
            foreach (var width in new[] { 360d, 430d, 800d })
            {
                card.Width = width;
                card.Height = 760;
                Pump();
                foreach (var name in new[] { "CopyButton", "NoteCopyButton", "LatexButton" })
                {
                    var button = Find<Button>(card, name);
                    var point = button.TranslatePoint(new Point(), card);
                    Check(point.X >= 0 && point.X + button.ActualWidth <= card.ActualWidth + 1 &&
                        point.Y >= 0 && point.Y + button.ActualHeight <= card.ActualHeight + 1,
                        $"{(dark ? "深色" : "浅色")} {width} DIP {name} 未越界");
                }
                Capture(card, $"{(dark ? "dark" : "light")}-{width}.png");
            }
        }
        card.Close();
        Pump();
        Check(png.All(value => value == 0), "关闭清零截图");
        ApplyTheme(false);
        var closed = CreateCard();
        closed.ShowLoadingNear(new ScreenPoint(120, 100), TranslationMode.Paragraph);
        closed.ShowParagraph(Translation);
        closed.Close();
        Pump();
        Check(closed.IsClosed, "关闭后迟到布局回调不会复活窗口");
        var fallback = new MathTextView { Text = @"前文 $\unsupportedcommand{x}$ 后文" };
        Check(fallback.FallbackFormulaCount == 1 && fallback.Text.Contains("后文"),
            "不支持的公式保留源码且正文不丢失");
        RunSettingsChecks(service);
        RunPdfFormulaChecks();
        RunReadingExperienceChecks();
        RunDisplayFormulaChecks();
    }

    private static void RunDisplayFormulaChecks()
    {
        foreach (var latex in new[] { @"\mathbb{E}", MedVrObjectiveExample.Formula, MedVrObjectiveExample.FormulaFromImage })
        {
            var prepared = LatexRenderPolicy.Prepare(latex);
            _ = new MathFontFormulaView(prepared, 21);
        }
        var view = new MathTextView { Text = MedVrObjectiveExample.Translation };
        Check(view.FallbackFormulaCount == 0 && view.RenderedFormulaCount == 9,
            "MedVR 截图中的独立期望公式与八处行内公式全部排版");
        var alphabet = new MathFontFormulaView(@"\mathbb{ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789}", 21);
        Check(alphabet.BlackboardGlyphCount == 62, "黑板字体使用真实字形，覆盖期望、数域、拉丁字母与数字");
        var expectation = new MathFontFormulaView(@"\mathbb{E}", 32);
        expectation.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Check(expectation.DesiredSize.Width > 10 && expectation.DesiredSize.Height > 15,
            "期望符号具有实际可见的字形面积，不能退化为细线");
        Check(new MathFontFormulaView(@"\mathbb E+\mathbf{h}_{\ell,j}", 21) is
            { BlackboardGlyphCount: 1, BoldGlyphCount: 1 }, "黑板期望与粗体向量同时出现时保留各自字重");
        string? copied = null;
        var card = new TranslationCardWindow(() => RememberedCardSize.Disabled, value => copied = value);
        card.ShowLoadingNear(new ScreenPoint(120, 100), TranslationMode.Paragraph);
        card.ShowParagraph(MedVrObjectiveExample.Translation);
        Pump();
        card.Width = 640;
        card.Height = 790;
        Pump();
        var result = Find<MathTextView>(card, "ResultText");
        Check(result.Document.Blocks.OfType<System.Windows.Documents.BlockUIContainer>().Count() == 1,
            "长独立公式保留单独的排版块");
        var wideFormulaScroll = (ScrollViewer)((Border)result.FormulaElements[1]).Child;
        Check(wideFormulaScroll.ScrollableWidth < 1, "舒展宽度下适度缩放使此独立公式完整呈现");
        Click(card, "CopyButton");
        Check(copied == MedVrObjectiveExample.Translation, "显示适配不改写复制的公式源码");
        Capture(card, "medvr-display-formula-light.png");
        var fromImage = MedVrObjectiveExample.Translation.Replace(MedVrObjectiveExample.Formula,
            MedVrObjectiveExample.FormulaFromImage, StringComparison.Ordinal);
        card.ShowParagraph(fromImage);
        Pump();
        Check(result.FallbackFormulaCount == 0, "原图公式的 max 下标、轨迹花体与编号可以共同排版");
        Capture(card, "medvr-original-formula-light.png");
        ApplyTheme(true);
        Pump();
        Capture(card, "medvr-original-formula-dark.png");
        card.Width = 360;
        Pump();
        Check(result.FallbackFormulaCount == 0 && result.ActualWidth < card.ActualWidth,
            "窄卡片保留独立公式渲染，不横向撑开正文");
        var formulaScroll = (ScrollViewer)((Border)result.FormulaElements[1]).Child;
        formulaScroll.ScrollToRightEnd();
        Pump();
        Check(formulaScroll.HorizontalOffset > 0, "窄卡片的长公式可横向滚动查看尾部");
        Capture(card, "medvr-original-formula-narrow-dark.png");
        card.Close();
        ApplyTheme(false);
    }

    private static void RunReadingExperienceChecks()
    {
        string? copied = null;
        var card = new TranslationCardWindow(() => RememberedCardSize.Disabled, value => copied = value);
        card.ShowLoadingNear(new ScreenPoint(120, 100), TranslationMode.Paragraph);
        card.SetSource(Source, false);
        card.SetLatexSource(Source, null);
        var longText = string.Join("\n\n", Enumerable.Repeat(ActivationDifferenceExample.TransformerFromImage, 3));
        card.ShowParagraph(longText, mathNeedsReview: true);
        Pump();
        card.Width = 430;
        card.Height = 640;
        Pump();
        var result = Find<MathTextView>(card, "ResultText");
        var scroll = Find<ScrollViewer>(card, "ResultScrollViewer");
        Check(Find<FrameworkElement>(card, "ReadingToolbar").IsVisible, "完成后提供阅读工具栏");
        Check(result.Document.LineHeight >= result.Document.FontSize * 1.6, "正文增加行距且不裁剪高公式");
        Click(card, "LargerTextButton");
        Click(card, "LargerTextButton");
        Pump();
        Check(Math.Abs(result.ReadingScale - 1.2) < 0.001 &&
            Find<MathTextView>(card, "LatexText").ReadingScale == result.ReadingScale,
            "正文与公式转换区使用相同阅读缩放");
        Check(result.RenderedFormulaCount > 0 && result.FallbackFormulaCount == 0, "缩放保留全部复合公式");
        for (var index = 0; index < 5; index++) Click(card, "LargerTextButton");
        Check(!Find<Button>(card, "LargerTextButton").IsEnabled && result.ReadingScale == 1.4,
            "字号上限防止卡片失控");
        Click(card, "ReadingScaleButton");
        Pump();
        Check(result.ReadingScale == 1 && Find<Button>(card, "LargerTextButton").IsEnabled, "一键恢复字号");
        scroll.ScrollToVerticalOffset(scroll.ScrollableHeight * 0.4);
        Pump();
        var readingRatio = scroll.VerticalOffset / scroll.ScrollableHeight;
        Click(card, "LargerTextButton");
        Pump();
        Check(Math.Abs(scroll.VerticalOffset / scroll.ScrollableHeight - readingRatio) < 0.03,
            "调整字号保留相对阅读位置");
        Click(card, "ReadingScaleButton");
        Pump();

        for (var index = 0; index < 16; index++) Click(card, "NextFormulaButton");
        Pump();
        Check(scroll.VerticalOffset > 0 && Find<Button>(card, "NextFormulaButton").Content.ToString()!.Contains("/"),
            "公式导航实际滚动到后续公式");
        var formulaHost = result.FormulaElements[0];
        formulaHost.ContextMenu!.PlacementTarget = formulaHost;
        formulaHost.ContextMenu.IsOpen = true;
        Pump();
        var previewItem = (MenuItem)formulaHost.ContextMenu.Items[1];
        var preview = (MathTextView)((ScrollViewer)previewItem.Header).Content;
        Check(preview.ReadingScale == 1.6 && preview.RenderedFormulaCount == 1,
            "单公式菜单按大字号渲染可读预览");
        Capture(formulaHost.ContextMenu, "reading-formula-preview.png");
        ApplyTheme(true);
        Pump();
        Capture(formulaHost.ContextMenu, "reading-formula-preview-dark.png");
        ApplyTheme(false);
        Pump();
        ((MenuItem)formulaHost.ContextMenu.Items[^1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(copied == "$L$", "单公式复制保留原始分隔符与内容");
        Check(Find<TextBlock>(card, "StatusText").Text.Contains("公式待核对") &&
            Find<TextBlock>(card, "CopyFeedbackText").Text.Contains("公式"), "复制反馈不覆盖公式核对状态");
        formulaHost.ContextMenu.IsOpen = false;
        Click(card, "CopyButton");
        Check(copied == longText, "正文复制仍完整保留 LaTeX");

        var width = card.Width;
        var height = card.Height;
        var rememberedEvents = 0;
        card.CardResized += (_, _) => rememberedEvents++;
        Click(card, "ComfortableReadingButton");
        Pump();
        Check(card.Width >= width && card.Width >= 600, "舒展阅读增加可用行宽");
        Click(card, "ComfortableReadingButton");
        Pump();
        Check(Math.Abs(card.Width - width) < 1 && Math.Abs(card.Height - height) < 1 &&
            rememberedEvents == 0, "舒展还原原尺寸且不污染尺寸记忆");

        card.ShowLoadingNear(new ScreenPoint(120, 100), TranslationMode.Paragraph);
        Check(Find<TextBlock>(card, "CopyFeedbackText").Visibility == Visibility.Collapsed,
            "新翻译清除上次复制提示");
        card.ShowStreaming(longText);
        Pump();
        Check(scroll.VerticalOffset > 0, "流式输出初始跟随末尾");
        scroll.ScrollToTop();
        Pump();
        card.ShowStreaming(longText + "\n\n" + Translation);
        Pump();
        Check(scroll.VerticalOffset < 1, "回看前文时新增译文不抢走滚动位置");
        scroll.ScrollToVerticalOffset(scroll.ScrollableHeight * 0.4);
        Pump();
        var readingOffset = scroll.VerticalOffset;
        card.ShowStreaming(longText + "\n\n" + Translation + "\n\n" + Translation);
        Pump();
        Check(Math.Abs(scroll.VerticalOffset - readingOffset) < 1, "流式增长保持段落中途的阅读位置");
        card.ShowParagraph(ActivationDifferenceExample.TransformerFromImage);
        Pump();
        Click(card, "ComfortableReadingButton");
        Pump();
        Click(card, "LargerTextButton");
        Pump();
        Capture(card, "reading-comfort-light.png");
        ApplyTheme(true);
        Pump();
        Capture(card, "reading-comfort-dark.png");
        Click(card, "ComfortableReadingButton");
        card.Width = 360;
        card.Height = 650;
        Pump();
        foreach (var name in new[] { "LargerTextButton", "ComfortableReadingButton", "NextFormulaButton", "CopyButton" })
        {
            var button = Find<Button>(card, name);
            var point = button.TranslatePoint(new Point(), card);
            Check(point.X >= 0 && point.X + button.ActualWidth <= card.ActualWidth + 1 &&
                point.Y + button.ActualHeight <= card.ActualHeight + 1, "窄卡片阅读操作不越界：" + name);
        }
        Capture(card, "reading-narrow-dark.png");
        card.Close();
        Pump();
        ApplyTheme(false);
    }

    private static void RunPdfFormulaChecks()
    {
        var handler = new FormulaHttpHandler();
        var allowScreenshot = true;
        using var client = new HttpClient(handler);
        using var controller = new SelectionTranslationController(
            new OpenAiCompatibleTranslationService(client),
            () => new TranslationServiceOptions { Model = "text-model", ApiKey = "test-key" },
            () => new TranslationServiceOptions { Model = "vision-model", ApiKey = "test-vision-key" },
            new FakeOcr(), VocabularyBookService.CreateDefault(), () => { }, () => { },
            () => allowScreenshot, () => new RememberedCardSize(false, null), _ => { });
        var captureRequested = 0;
        controller.FormulaImageRequested += (_, _) => captureRequested++;
        controller.TranslateOcrText(ActivationDifferenceExample.Source, new ScreenPoint(120, 100), null);
        Pump();
        var card = Application.Current.Windows.OfType<TranslationCardWindow>().Single();
        var result = Find<MathTextView>(card, "ResultText");
        Check(handler.Count == 2 && result.Text == ActivationDifferenceExample.Repaired,
            "真实 PDF 复制样例经过 HTTP 假服务自动整理后进入译文区");
        Check(result.RenderedFormulaCount == 8 && result.FallbackFormulaCount == 0,
            "未标记公式完成整理后真正渲染为八处行内公式");
        Check(Find<TextBlock>(card, "StatusText").Text.Contains("公式待核对"), "损坏的源公式不能标成翻译成功");
        Check(Find<Button>(card, "FormulaImageButton").Visibility == Visibility.Visible, "提供原图校对入口");
        Click(card, "FormulaImageButton");
        Check(captureRequested == 1 && handler.Count == 2, "点击框选入口不直接发送截图");
        card.Width = 430;
        card.Height = 720;
        Pump();
        Capture(card, "pdf-formula-review-430.png");

        card.SetLatexSource(ActivationDifferenceExample.Source, File.ReadAllBytes("tests/assets/ocr-test.png"));
        Click(card, "LatexButton");
        Pump();
        var latex = Find<MathTextView>(card, "LatexText");
        foreach (var part in MathTextParser.Parse(latex.Text).Where(part => part.Kind != MathTextKind.Text))
        {
            var probe = new MathTextView { Text = part.Source };
            if (probe.FallbackFormulaCount > 0) Console.Error.WriteLine("公式无法渲染：" + part.Source);
        }
        Check(new MathFontFormulaView(@"\boldsymbol{\delta}_{\ell,0}", 15).BoldGlyphCount == 1,
            "只加粗 delta，不加粗作用域外的层索引和下标");
        Check(new MathFontFormulaView(@"\bar{\boldsymbol{\delta}}_j", 15).BoldGlyphCount == 1,
            "平均值横线可包裹粗体希腊字母");
        Check(new MathFontFormulaView(@"\mathbf{ABC}+\bm{x}", 15).BoldGlyphCount == 4,
            "兼容粗体矩阵标记和 bm 变量");
        Check(handler.SawImage && handler.Count == 3, "转 LaTeX 使用用户框选的图片及公式模型");
        Check(latex.RenderedFormulaCount == 8 && latex.FallbackFormulaCount == 0,
            "按原图转录的粗体希腊字母、平均横线、数据集上标和取整分式均能渲染");
        Check(latex.Text.Contains("〔注 2〕") && !latex.Text.Contains(@"\rfloor^{2}"), "脚注独立于数学指数");
        card.ShowParagraph(ActivationDifferenceExample.Repaired, mathNeedsReview: true);
        Check(Find<Button>(card, "FormulaImageButton").Content.ToString() == "按原图校对译文",
            "OCR 截图可直接校对，无需重复框选");
        allowScreenshot = false;
        Click(card, "FormulaImageButton");
        Pump();
        Check(handler.Count == 3 && result.Text == ActivationDifferenceExample.Repaired,
            "校对仍遵守截图开关，关闭时不请求也不覆盖原译文");
        allowScreenshot = true;
        handler.FailNext = true;
        Click(card, "FormulaImageButton");
        Pump();
        Check(handler.Count == 4 && result.Text == ActivationDifferenceExample.Repaired,
            "原图校对被服务拒绝时保留已有译文");
        Check(Find<Button>(card, "FormulaImageButton").IsEnabled, "原图校对失败后按钮恢复");
        Click(card, "FormulaImageButton");
        Pump();
        Check(handler.Count == 5 && result.Text == ActivationDifferenceExample.TransformerFromImage,
            "视觉校对直接替换译文区，保留整段正文");
        Check(handler.ImageOnlyCorrection, "原图校对请求不夹带错误的 OCR 草稿");
        foreach (var part in MathTextParser.Parse(result.Text).Where(part => part.Kind != MathTextKind.Text))
        {
            var probe = new MathTextView { Text = part.Source };
            if (probe.FallbackFormulaCount == 0) continue;
            Console.Error.WriteLine("OCR 公式无法渲染：" + part.Source);
            var prepared = LatexRenderPolicy.Prepare(part.Content);
            try
            {
                _ = new MathFontFormulaView(prepared, 15);
            }
            catch (Exception exception) { Console.Error.WriteLine(exception.Message); }
        }
        Check(result.FallbackFormulaCount == 0 &&
            result.RenderedFormulaCount == MathTextParser.Parse(result.Text).Count(part => part.Kind != MathTextKind.Text),
            "OCR 原图样例的 base/ft 上标、粗体 h、实数域与复合下标全部排版");
        Check(Find<FrameworkElement>(card, "LatexShelf").Visibility == Visibility.Collapsed &&
            Find<TextBlock>(card, "StatusText").Text == "已按原图校对", "校对完成后只保留一份主译文");
        card.Width = 540;
        card.Height = 610;
        Pump();
        Capture(card, "ocr-formula-image-example-540.png");
        ApplyTheme(true);
        Pump();
        Capture(card, "ocr-formula-image-example-dark-540.png");
        ApplyTheme(false);
        card.Close();
        Pump();

        var imageExample = CreateCard();
        imageExample.ShowLoadingNear(new ScreenPoint(120, 100), TranslationMode.Paragraph);
        imageExample.ShowParagraph(ActivationDifferenceExample.FromImage);
        imageExample.Width = 430;
        imageExample.Height = 650;
        Pump();
        Capture(imageExample, "pdf-formula-image-example-430.png");
        Check(Find<Button>(imageExample, "FormulaImageButton").Visibility == Visibility.Collapsed,
            "规范公式不显示损坏警告入口");
        ApplyTheme(true);
        Pump();
        Capture(imageExample, "pdf-formula-image-example-dark-430.png");
        imageExample.Close();
        Pump();
        ApplyTheme(false);
    }

    private sealed class FormulaHttpHandler : HttpMessageHandler
    {
        public int Count { get; private set; }
        public bool SawImage { get; private set; }
        public bool FailNext { get; set; }
        public bool ImageOnlyCorrection { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Count++;
            if (FailNext)
            {
                FailNext = false;
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("{}")
                };
            }
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            if (Count >= 3)
            {
                var root = body.RootElement;
                var user = root.GetProperty("messages")[1].GetProperty("content");
                SawImage = root.GetProperty("model").GetString() == "vision-model" &&
                    user.ValueKind == JsonValueKind.Array && user[0].GetProperty("type").GetString() == "image_url";
                if (Count == 5)
                    ImageOnlyCorrection = user[1].GetProperty("text").GetString() == TranslationPrompts.LatexImageOnlyUserHint;
            }
            var text = Count == 1 ? ActivationDifferenceExample.Broken :
                Count == 2 ? ActivationDifferenceExample.Repaired :
                Count == 3 ? ActivationDifferenceExample.FromImage : ActivationDifferenceExample.TransformerFromImage;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    choices = new[] { new { message = new { content = text }, finish_reason = "stop" } }
                }), System.Text.Encoding.UTF8, "application/json")
            };
        }
    }

    private static void RunSettingsChecks(ITranslationService service)
    {
        var snapshot = new SettingsSnapshot(new ApplicationSettings
        {
            ActiveTranslationProfileId = "text",
            LatexTranslationProfileId = "vision",
            LatexSendScreenshot = false,
            HasCompletedOnboarding = true,
            TranslationProfiles =
            [
                new() { Id = "text", Name = "论文翻译", Model = "text-model" },
                new() { Id = "vision", Name = "公式视觉", Model = "vision-model" }
            ]
        }, new Dictionary<string, string>());
        var settings = new MainWindow(snapshot,
            new UserSettingsRepository("artifacts/reading-qa/test-settings.json", new TestKeyStore()),
            new StartupRegistrationService(), service,
            new OcrServiceStatus(OcrEngineKind.Tesseract, true, "本地测试"), []);
        var formulaChoice = Find<ComboBox>(settings, "LatexProfileComboBox");
        Check(Find<ComboBox>(settings, "EnglishHotkeyComboBox").SelectedItem as string == "F9",
            "设置恢复中译英快捷键 F9");
        Check(formulaChoice.SelectedItem?.ToString() == "公式视觉", "设置恢复独立公式模型");
        Find<TextBox>(settings, "ProfileNameBox").Text = "论文翻译已改名";
        Check(formulaChoice.SelectedItem?.ToString() == "公式视觉", "改名不改变任务模型映射");
        Find<CheckBox>(settings, "SeparateLatexProfileCheckBox").IsChecked = false;
        Pump();
        Check(!formulaChoice.IsEnabled, "关闭独立配置后下拉框禁用");
        Check(Find<CheckBox>(settings, "LatexScreenshotCheckBox").IsChecked == false,
            "保留关闭截图上传的选择");
        settings.Close();
    }

    private sealed class TestKeyStore : IApiKeyStore
    {
        public Task<CredentialReadResult> ReadAsync(CancellationToken token) =>
            Task.FromResult(CredentialReadResult.Loaded(""));
        public Task WriteAsync(string payload, CancellationToken token) =>
            throw new InvalidOperationException("窗口检查不得写入凭据");
    }

    private static TranslationCardWindow CreateCard()
    {
        var card = new TranslationCardWindow(() => new RememberedCardSize(false, null));
        card.CloseRequested += (_, _) => card.Close();
        return card;
    }

    private static void ApplyTheme(bool dark)
    {
        var merged = Application.Current.Resources.MergedDictionaries;
        merged.Clear();
        merged.Add(new ResourceDictionary
        {
            Source = new Uri($"/LightTranslate;component/Themes/{(dark ? "Dark" : "Light")}.xaml",
                UriKind.Relative)
        });
    }

    private static T Find<T>(FrameworkElement window, string name) where T : class =>
        (T)window.FindName(name);

    private static void Click(Window window, string name) =>
        Find<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Check(bool success, string name)
    {
        if (!success) throw new InvalidOperationException(name);
        _checks++;
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(() => frame.Continue = false,
            DispatcherPriority.ApplicationIdle);
        Dispatcher.PushFrame(frame);
    }

    private static void Capture(FrameworkElement window, string file)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * 2),
            (int)Math.Ceiling(window.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory("artifacts/reading-qa");
        using var stream = File.Create(Path.Combine("artifacts/reading-qa", file));
        encoder.Save(stream);
    }

    private sealed class FakeOcr : IOcrService
    {
        public OcrServiceStatus Status => throw new NotSupportedException();
        public Task<OcrRecognitionResult> RecognizeAsync(OcrImage image,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeTranslationService : ITranslationService
    {
        public bool FailTranslation { get; set; }
        public bool HangLatex { get; set; }
        public string? LatexModel { get; private set; }
        public string? LatexKey { get; private set; }
        public int ImageLength { get; private set; }

        public Task<TranslationResult> TranslateAsync(string text, TranslationMode mode,
            TranslationServiceOptions options, IProgress<string>? progress, CancellationToken token)
        {
            progress?.Report("迟到的旧进度");
            return FailTranslation
                ? Task.FromException<TranslationResult>(new TranslationException(
                    TranslationFailureKind.StreamInterrupted, "连接中断", partialText: "部分译文"))
                : Task.FromResult(TranslationResult.Paragraph(Translation));
        }

        public async Task<string> ConvertToLatexAsync(LatexConversionRequest request,
            TranslationServiceOptions options, CancellationToken token)
        {
            LatexModel = options.Model;
            LatexKey = options.ApiKey;
            ImageLength = request.Png.Length;
            if (HangLatex) await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Latex;
        }

        public Task<ConnectionTestResult> TestConnectionAsync(TranslationServiceOptions options,
            CancellationToken token) => throw new NotSupportedException();
    }
}
