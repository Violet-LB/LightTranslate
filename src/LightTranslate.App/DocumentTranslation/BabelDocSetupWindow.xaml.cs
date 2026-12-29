using System.Windows;
using LightTranslate.Infrastructure.Documents;

namespace LightTranslate.DocumentTranslation;

public partial class BabelDocSetupWindow : Window
{
    private readonly BabelDocSetupService _service;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly bool _offline;
    private bool _installing;
    private bool _operation;
    private bool _closing;

    public BabelDocSetupWindow() : this(null) { }

    internal BabelDocSetupWindow(string? packageDirectory)
    {
        _offline = packageDirectory != null;
        _service = new BabelDocSetupService(packageDirectory:packageDirectory, skipExistingCheck:_offline);
        InitializeComponent();
        if (_offline)
        {
            Title = "轻译 · BabelDOC 独立安装与修复";
            Heading.Text = "安装或修复 BabelDOC";
            Description.Text = "在当前 Windows 用户目录准备独立 Python 和 BabelDOC（AGPL-3.0）。使用随附文件，无需安装系统 Python 或修改安全设置。请在系统盘预留 2 GB。";
        }
    }

    public bool Installed { get; private set; }

    private void Report(string line)
    {
        if (_closing || string.IsNullOrWhiteSpace(line)) return;
        if (line.StartsWith("Processing ",StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("Looking in links:",StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("Installing collected packages:",StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("Successfully installed",StringComparison.OrdinalIgnoreCase)) return;
        LogBox.AppendText(line + Environment.NewLine);
        LogBox.ScrollToEnd();
    }

    private async void Window_OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_operation || _closing) return;
        _operation = true;
        BusyBar.Visibility = Visibility.Visible;
        StatusText.Text = "正在检查已有引擎能否启动…";
        try
        {
            var result = await _service.CheckAsync(_cancellation.Token);
            if (_closing) return;
            Installed = result.Succeeded;
            InstallButton.Content = Installed ? "已安装" : result.Message.Contains("修复") ? "修复安装" : "开始安装";
            StatusText.Text = result.Message;
            Report(result.Message);
            if (!Installed) Report("安装过程中可以取消，下次会复用已经校验的文件。");
        }
        catch (OperationCanceledException) { }
        catch (Exception) { StatusText.Text = "未找到可正常启动的引擎，可以修复安装。"; InstallButton.Content = "修复安装"; }
        finally
        {
            _operation = false;
            if (_closing) _cancellation.Dispose();
            else { InstallButton.IsEnabled = !Installed; BusyBar.Visibility = Visibility.Collapsed; }
        }
    }

    private async void InstallButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_installing || _operation || _closing || Installed) return;
        _operation = _installing = true;
        InstallButton.IsEnabled = false;
        InstallButton.Content = "安装中…";
        CloseButton.Content = "取消安装";
        BusyBar.Visibility = Visibility.Visible;
        StatusText.SetResourceReference(ForegroundProperty,"MutedTextBrush");
        StatusText.Text = _offline ? "正在使用本地安装文件，请保持窗口打开。" : "安装期间需要联网，首次翻译可能还需获取模型和字体。";
        var progress = new Progress<string>(line=>Report(line));
        try
        {
            var result = await _service.EnsureInstalledAsync(progress,_cancellation.Token);
            if (_closing) return;
            Installed = result.Succeeded;
            StatusText.Text = result.Message;
            StatusText.SetResourceReference(ForegroundProperty,Installed?"SuccessBrush":"DangerBrush");
            if (!Installed) Report(result.Message);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!_closing) StatusText.Text = "未能完成安装。"+ex.Message;
        }
        finally
        {
            _operation = _installing = false;
            if (_closing) _cancellation.Dispose();
            else
            {
                CloseButton.Content = Installed ? "完成" : "关闭";
                InstallButton.Content = Installed ? "已安装" : "重试安装";
                BusyBar.Visibility = Visibility.Collapsed;
                InstallButton.IsEnabled = !Installed;
            }
        }
    }

    private void CloseButton_OnClick(object sender, RoutedEventArgs e) => Close();
    private void Window_OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _closing=true;
        _cancellation.Cancel();
        if (!_operation) _cancellation.Dispose();
    }
}

