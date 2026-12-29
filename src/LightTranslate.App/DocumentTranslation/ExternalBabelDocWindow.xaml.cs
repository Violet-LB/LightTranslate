using System.Diagnostics;
using System.IO;
using System.Windows;
using LightTranslate.Infrastructure.Documents;

namespace LightTranslate.DocumentTranslation;

/// <summary>
/// BabelDOC 外部进程的进度窗：显示实时日志，完成后可打开双语/仅译文 PDF。
/// 外部进程是独立 AGPL 组件，轻译只负责调用，不打包其代码。
/// </summary>
public partial class ExternalBabelDocWindow : Window
{
    private readonly BabelDocTranslationService _service = new();
    private readonly BabelDocTranslationRequest _request;
    private readonly CancellationTokenSource _cancellation = new();
    private string? _dualPath;
    private string? _monoPath;
    private string? _trackingPath;
    private bool _started;
    internal event Action<Core.Reading.ReadingSnapshot>? ReadingRequested;

    public ExternalBabelDocWindow(
        string sourcePath,
        string model,
        string baseUrl,
        string apiKey,
        bool thinkingDisabled = true)
    {
        InitializeComponent();
        var outputRoot = Path.Combine(
            Path.GetTempPath(),
            "LightTranslate",
            "babeldoc");
        Directory.CreateDirectory(outputRoot);
        _request = new BabelDocTranslationRequest(
            sourcePath,
            outputRoot,
            model,
            baseUrl,
            apiKey,
            thinkingDisabled);
    }

    private async void Window_OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_started)
        {
            return;
        }

        _started = true;
        var progress = new Progress<string>(line =>
        {
            LogBox.AppendText(line + Environment.NewLine);
            LogBox.ScrollToEnd();
        });
        try
        {
            var result = await _service.TranslateAsync(
                _request,
                progress,
                _cancellation.Token);
            BusyBar.IsIndeterminate = false;
            BusyBar.Visibility = Visibility.Collapsed;
            if (!result.Succeeded)
            {
                StatusText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
                StatusText.Text = result.Message;
                CancelButton.Content = "关闭";
                return;
            }

            _dualPath = result.DualPath;
            _monoPath = result.MonoPath;
            _trackingPath = result.TrackingPath;
            OpenDualButton.IsEnabled = !string.IsNullOrEmpty(_dualPath);
            OpenMonoButton.IsEnabled = !string.IsNullOrEmpty(_monoPath);
            SaveDualButton.IsEnabled = OpenDualButton.IsEnabled;
            SaveMonoButton.IsEnabled = OpenMonoButton.IsEnabled;
            ExportMarkdownButton.IsEnabled = !string.IsNullOrEmpty(_trackingPath);
            StudyButton.IsEnabled = ExportMarkdownButton.IsEnabled;
            StatusText.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
            StatusText.Text = "翻译完成：可打开 / 保存双语、译文 PDF，或导出可重排 Markdown。";
            CancelButton.Content = "关闭";
        }
        catch (OperationCanceledException)
        {
            Close();
        }
        catch (Exception exception)
        {
            BusyBar.IsIndeterminate = false;
            BusyBar.Visibility = Visibility.Collapsed;
            StatusText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            StatusText.Text = $"外部引擎失败：{exception.Message}";
            CancelButton.Content = "关闭";
        }
    }

    private async void Study_Click(object sender, RoutedEventArgs e)
    {
        if (_trackingPath is null) return;
        StudyButton.IsEnabled = false;
        try
        {
            var token = _cancellation.Token;
            var snapshot = await Task.Run(() => BabelDocMarkdownExporter.ReadForStudyAsync(_trackingPath, token), token);
            if (!token.IsCancellationRequested) ReadingRequested?.Invoke(snapshot);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            StatusText.SetResourceReference(ForegroundProperty, "DangerBrush");
            StatusText.Text = "无法从 BabelDOC 跟踪文件读取原译文，请直接打开双语 PDF。";
        }
        finally { StudyButton.IsEnabled = true; }
    }

    private void SaveDualButton_OnClick(object sender, RoutedEventArgs e) =>
        SavePdf(_dualPath, "保存双语 PDF");

    private void SaveMonoButton_OnClick(object sender, RoutedEventArgs e) =>
        SavePdf(_monoPath, "保存译文 PDF");

    private void SavePdf(string? source, string title)
    {
        if (string.IsNullOrEmpty(source) || !File.Exists(source))
        {
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = title,
            Filter = "PDF 文件 (*.pdf)|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            FileName = Path.GetFileName(source),
            InitialDirectory = Path.GetDirectoryName(source) ?? string.Empty
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            File.Copy(source, dialog.FileName, overwrite: true);
            StatusText.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
            StatusText.Text = $"已保存：{dialog.FileName}";
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            NotSupportedException)
        {
            StatusText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            StatusText.Text = $"保存失败：{exception.Message}";
        }
    }

    private async void ExportMarkdownButton_OnClick(
        object sender,
        RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_trackingPath))
        {
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出 Markdown",
            Filter = "Markdown 文件 (*.md)|*.md",
            DefaultExt = ".md",
            AddExtension = true,
            FileName = Path.GetFileNameWithoutExtension(_request.SourcePath) + ".md",
            InitialDirectory = Path.GetDirectoryName(_request.SourcePath) ?? string.Empty
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        ExportMarkdownButton.IsEnabled = false;
        StatusText.Foreground = (System.Windows.Media.Brush)FindResource("MutedTextBrush");
        StatusText.Text = "正在生成 Markdown…";
        var result = await BabelDocMarkdownExporter.ExportAsync(
            _trackingPath,
            dialog.FileName,
            overwrite: true);
        StatusText.Foreground = (System.Windows.Media.Brush)FindResource(
            result.Succeeded ? "SuccessBrush" : "DangerBrush");
        StatusText.Text = result.Message;
        ExportMarkdownButton.IsEnabled = true;
    }

    private void OpenDualButton_OnClick(object sender, RoutedEventArgs e) =>
        OpenFile(_dualPath);

    private void OpenMonoButton_OnClick(object sender, RoutedEventArgs e) =>
        OpenFile(_monoPath);

    private static void OpenFile(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return;
        }

        Process.Start(new ProcessStartInfo(path)
        {
            UseShellExecute = true
        });
    }

    private void CancelButton_OnClick(object sender, RoutedEventArgs e)
    {
        _cancellation.Cancel();
        Close();
    }

    private void Window_OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _cancellation.Cancel();
        _cancellation.Dispose();
    }
}
