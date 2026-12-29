using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    private async void Open_Click(object sender, RoutedEventArgs e) => await PickFileAsync();

    private async Task PickFileAsync(bool savedOnly = false)
    {
        if (Busy) return;
        const string filter = "轻译研读文件 (*.qyread)|*.qyread";
        var picker = new OpenFileDialog
        {
            Title = savedOnly ? "继续研读" : "在本机打开文档",
            Filter = savedOnly ? filter :
                "支持的文档|*.pdf;*.md;*.markdown;*.qyread|PDF|*.pdf|Markdown|*.md;*.markdown|" + filter,
            CheckFileExists = true, Multiselect = false, AddToRecent = false
        };
        if (picker.ShowDialog(this) == true) await OpenAsync(picker.FileName);
    }

    private static string? DroppedFile(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) ||
            e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: 1 } files) return null;
        var extension = Path.GetExtension(files[0]).ToLowerInvariant();
        return extension is ".pdf" or ".md" or ".markdown" or ReadingFile.Extension ? files[0] : null;
    }

    private string[]? BatchDrop(DragEventArgs e)
    {
        if (Library is null || Library.Paused || e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length < 2)
            return null;
        return files;
    }

    private void File_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = !Busy && (DroppedFile(e) is not null || BatchDrop(e) is not null) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void File_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Handled = true;
        if (Library is { Paused:false } && Home.Shelf.DropFolder(e.GetPosition(Home.Shelf.Topics)) is { } topic &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files)
            await ImportLibraryAsync(files,topic);
        else if (BatchDrop(e) is { } paths) await ImportLibraryAsync(paths);
        else if (DroppedFile(e) is { } path) await OpenAsync(path);
        else Notify("请一次拖入一份 PDF、Markdown 或轻译研读文件。", true);
    }

    internal async Task OpenAsync(string path)
    {
        if (Busy || !CanReplace()) return;
        await FileOperation("正在本机解析文档…", async token =>
        {
            if (ReadingFile.IsReadingFile(path))
            {
                var saved = await ReadingFile.LoadAsync(path, token);
                var available = await HasMatchingPdfAsync(saved, token);
                token.ThrowIfCancellationRequested();
                var restored = available && PdfStudyUpgrade.Needed(saved)
                    ? (await TryReparseAsync(new(saved,null),token)).Paper! : saved;
                // 重新解析时保留独立旧文件，Ctrl+S 提示选择新存档。
                await IndexAsync(restored, ReferenceEquals(saved,restored) ? path : "", available, token);
                if(!ReferenceEquals(saved,restored)) Notify(UpgradeMessage(restored)+"原存档未改动。");
                return;
            }

            if (await ResumeExistingAsync(path, token)) return;
            var result = await _services.Translator.ReadAsync(path, token);
            token.ThrowIfCancellationRequested();
            if (result.Layout is not { } layout)
            {
                Notify(result.Message, true);
                return;
            }
            var isPdf = layout.Kind == DocumentKind.Pdf;
            var digest = isPdf || Library is not null ? await ReadingFile.DigestAsync(path, token) : "";
            token.ThrowIfCancellationRequested();
            await IndexAsync(new ReadingSnapshot { Layout = ReadingGuide.EnsureReadablePages(layout),
                SourceDigest = digest, Appearance = new ReadingAppearance { PdfMargins = isPdf && Library != null } }, "", isPdf, token);
        });
    }

    internal async Task LoadTransferredAsync(ReadingSnapshot snapshot)
    {
        var layout = snapshot.Layout;
        if (layout.Kind != DocumentKind.Pdf || !File.Exists(layout.SourcePath))
        {
            await FileOperation("正在载入已有译文…", token => IndexAsync(snapshot, "", false, token));
            return;
        }
        await FileOperation("正在载入已有译文…", async token =>
        {
            var digest = await ReadingFile.DigestAsync(layout.SourcePath, token);
            token.ThrowIfCancellationRequested();
            await IndexAsync(snapshot with { SourceDigest = digest,
                Layout = ReadingGuide.EnsureReadablePages(layout) }, "", true, token);
        });
    }

    private static async Task<bool> HasMatchingPdfAsync(ReadingSnapshot saved, CancellationToken token)
    {
        var path = saved.Layout.SourcePath;
        if (saved.Layout.Kind != DocumentKind.Pdf || string.IsNullOrEmpty(saved.SourceDigest) ||
            !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            !string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(path)) return false;
        try { return await ReadingFile.DigestAsync(path, token) == saved.SourceDigest; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
    }

    internal async Task ReattachAsync(string path)
    {
        if (Busy || _snapshot is not { Layout.Kind: DocumentKind.Pdf } saved) return;
        await FileOperation("正在核对 PDF 原件…", async token =>
        {
            var candidate = saved with { Layout = saved.Layout with { SourcePath = path } };
            if (!await HasMatchingPdfAsync(candidate, token))
            {
                Notify("这份 PDF 与保存时不一致，已保留原来的文字和笔记。", true);
                return;
            }
            token.ThrowIfCancellationRequested();
            PagePreview.Clear();
            _snapshot = candidate;
            _pdfAvailable = _peek = true;
            SetDirty();
            UpdateHeader();
            ApplyPanels();
            Notify("文件内容一致，已恢复原页。Ctrl+S 可记住新位置。");
        });
    }

    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveAsync();

    private string BaseName()
    {
        var file = Path.GetFileNameWithoutExtension(SourcePath);
        return string.IsNullOrWhiteSpace(file) ? _snapshot?.IsExample == true ? "双语示例" : "片段研读" : file;
    }

    private bool DraftsReady()
    {
        var row = _rows.FirstOrDefault(HasDraft);
        if (row is null) return true;
        ShowHome(false);
        ShowInspector();
        Jump(row);
        Inspector.ReviewTab.IsChecked = true;
        Inspector.Draft.Focus();
        Notify("有一处修订草稿，请先应用或取消该修订。", true);
        return false;
    }

    private DateTime _savedWrite;
    private static DateTime LastWrite(string path) => path.Length > 0 && File.Exists(path)
        ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;

    private async Task SaveAsync(bool saveAs = false)
    {
        if (_snapshot is null || Busy || !DraftsReady()) return;
        if (!saveAs && _filePath.Length > 0 && _savedWrite != DateTime.MinValue && LastWrite(_filePath) == _savedWrite)
        {
            await SaveToAsync(_filePath);
            return;
        }
        var picker = new SaveFileDialog
        {
            Title = "保存加密研读文件 · 供本机当前 Windows 账户打开",
            DefaultExt = ReadingFile.Extension, Filter = "轻译研读文件 (*.qyread)|*.qyread",
            FileName = _filePath.Length == 0 ? BaseName() + ReadingFile.Extension : Path.GetFileName(_filePath),
            InitialDirectory = Path.GetDirectoryName(_filePath) ?? "",
            AddToRecent = false, OverwritePrompt = true
        };
        if (picker.ShowDialog(this) != true) return;
        await SaveToAsync(picker.FileName);
    }

    internal async Task SaveToAsync(string path)
    {
        if (Busy || _snapshot is null || !DraftsReady()) return;
        var data = Snapshot();
        await FileOperation("正在加密保存研读文件…", async token =>
        {
            await ReadingFile.SaveAsync(path, data, token);
            if (_closing) return;
            _filePath = path;
            _savedWrite = LastWrite(path);
            _dirty = false;
            if (Library is not null && !Library.Paused) { _tracked = true; await CommitAsync(true); }
            UpdateHeader();
            Notify("研读进度、术语、译文与摘录已加密保存。" +
                (data.Layout.Kind == DocumentKind.Pdf ? "请保留原 PDF，以便以后核对原页。" : ""));
        });
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (Busy || _snapshot is null) return;
        FeishuAction.IsEnabled = NotesAction.IsEnabled = HasNotes;
        MarginPdfAction.Visibility=Show(_snapshot.Layout.Kind==DocumentKind.Pdf);
        MarginPdfAction.IsEnabled=_pdfAvailable && (PageNotes.Annotations.Count>0 || _rows.Any(row=>row.HasTranslation || row.Note!=null));
        DualPdfAction.IsEnabled = TargetPdfAction.IsEnabled =
            _snapshot.Layout.Kind != DocumentKind.Pdf || _pdfAvailable;
        ExportPopup.IsOpen = true;
    }

    private async void ExportNotes_Click(object sender, RoutedEventArgs e) => await ChooseOutputAsync("Notes");

    private async void ExportChoice_Click(object sender, RoutedEventArgs e)
    {
        ExportPopup.IsOpen = false;
        if (sender is FrameworkElement { Tag: string value }) await ChooseOutputAsync(value);
    }

    private async Task ChooseOutputAsync(string choice)
    {
        if (Busy || _snapshot is null || !DraftsReady()) return;
        if (choice is "Notes" or "FilteredNotes" or "Feishu")
        {
            await ChooseNotebookAsync(choice);
            return;
        }
        var pdf = choice.EndsWith("Pdf", StringComparison.Ordinal);
        var extension = pdf ? ".pdf" : ".md";
        var suffix = choice=="MarginPdf" ? "（页边译注）" : choice.StartsWith("Dual", StringComparison.Ordinal) ? ".bilingual" : ".zh";
        var picker = new SaveFileDialog
        {
            Title = choice=="MarginPdf" ? "只导出带译注的原页 · 含原页内容和个人批注" : "导出文档 · 未译内容保留原文",
            DefaultExt = extension, AddToRecent = false, OverwritePrompt = true,
            InitialDirectory = Path.GetDirectoryName(SourcePath) ?? "",
            FileName = BaseName() + suffix + extension,
            Filter = pdf ? "PDF 文档|*.pdf" : "Markdown 文档|*.md"
        };
        if (picker.ShowDialog(this) == true) await ExportToAsync(picker.FileName, choice);
    }

    private async Task ChooseNotebookAsync(string choice)
    {
        if (!HasNotes)
        {
            Notify("请先添加一条原页笔记、段落摘录或术语。", true);
            return;
        }
        var snapshot = Snapshot();
        var feishu = choice == "Feishu";
        if (feishu && _writing && PageNotes.HasFilter) { choice = "FilteredNotes"; feishu = false; }
        var extension = ".docx";
        if (!feishu)
        {
            var preview = new NotebookExportWindow(snapshot, PageNotes.Active, PageNotes.Filtered,
                choice == "FilteredNotes") { Owner = this };
            if (preview.ShowDialog() != true) return;
            snapshot = preview.Selected;
            feishu = preview.IsFeishu;
            extension = preview.Extension;
        }
        var label = feishu ? "飞书导入版" : extension switch { ".pdf" => "PDF 笔记", ".md" => "Markdown 笔记", _ => "Word 笔记" };
        var picker = new SaveFileDialog
        {
            Title = $"保存{label}（明文，仅保存在本机）",
            AddToRecent = false, OverwritePrompt = true, AddExtension = true,
            InitialDirectory = Path.GetDirectoryName(SourcePath) ?? "",
            FileName = BaseName() + (feishu ? " 研读笔记（飞书版）" : " 研读笔记"),
            DefaultExt = extension, Filter = $"{label} (*{extension})|*{extension}"
        };
        if (picker.ShowDialog(this) != true) return;
        var chosen = picker.FileName;
        if (!Path.GetExtension(chosen).Equals(extension, StringComparison.OrdinalIgnoreCase))
        {
            chosen = Path.ChangeExtension(chosen, extension);
            if (File.Exists(chosen) && System.Windows.MessageBox.Show(this, "目标文件已存在，确认覆盖？",
                "导出研读笔记", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
        }
        await WriteNotebookAsync(chosen, snapshot, feishu);
    }

    internal async Task WriteNotebookAsync(string path, ReadingSnapshot notes, bool feishu)
    {
        if (Busy || _snapshot is null) return;
        ExportComplete.Visibility = Visibility.Collapsed;
        await FileOperation(feishu ? "正在排版并核对飞书版图文笔记…" : "正在导出图文笔记…", async token =>
        {
            var hint = feishu
                ? await NotebookExport.WriteFeishuAsync(path, notes, token, part => NotebookFormula.Render(part, Dispatcher, token))
                : await NotebookExport.WriteAsync(path, notes, token);
            Notify("已导出 " + Path.GetFileName(path) + (hint.Length > 0 ? " · " + hint : ""));
            if (feishu)
            {
                ExportComplete.Visibility = Visibility.Visible;
                ExportName.Text = Path.GetFileName(path);
                ExportName.ToolTip = path;
                ExportDetails.Text = hint + "。在飞书云文档选择“上传 → 导入为在线文档”，选取此文件。";
                ExportDetails.ToolTip = ExportDetails.Text;
                LocateExport.Tag = Path.GetFullPath(path);
            }
        });
    }

    internal async Task ExportToAsync(string path, string choice)
    {
        if (Busy || _snapshot is null) return;
        if (choice is "Notes" or "Feishu")
        {
            await WriteNotebookAsync(path, Snapshot(), choice == "Feishu");
            return;
        }
        var pdf = choice.EndsWith("Pdf", StringComparison.Ordinal);
        if (!string.Equals(Path.GetExtension(path), pdf ? ".pdf" : ".md", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path, SourcePath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path, _filePath, StringComparison.OrdinalIgnoreCase))
        {
            Notify("请使用正确扩展名，并选择不同于源文件的导出位置。", true);
            return;
        }
        var data = Snapshot();
        await FileOperation("正在导出…", async token =>
        {
            // 在同一目录内生成独立临时文件。写完再替换用户确认过的目标，避免失败时破坏旧文件。
            var target = Path.GetFullPath(path);
            var temp = Path.Combine(Path.GetDirectoryName(target)!,
                $".{Guid.NewGuid():N}{Path.GetExtension(path)}");
            try
            {
                string message;
                {
                    if (pdf && data.Layout.Kind == DocumentKind.Pdf && !await HasMatchingPdfAsync(data, token))
                    {
                        Notify("原 PDF 与研读记录不一致，已停止版式导出。仍可导出 Markdown。", true);
                        return;
                    }
                    if(choice=="MarginPdf")
                        message=await Task.Run(()=>MarginPdf.Write(temp,data,token),token);
                    else
                    {
                        var request = new DocumentExportRequest(data.Layout,
                            pdf ? DocumentExportFormat.Pdf : DocumentExportFormat.Markdown,
                            choice.StartsWith("Dual", StringComparison.Ordinal) ?
                                DocumentExportContent.Bilingual : DocumentExportContent.TranslationOnly,
                            temp, DualLayout: _services.Settings().DocumentDualLayout);
                        var result = await Task.Run(() => _services.Exporter.ExportAsync(request, token), token);
                        if (!result.Succeeded) { Notify(result.Message, true); return; }
                        message = result.Message;
                    }
                }
                token.ThrowIfCancellationRequested();
                File.Move(temp, target, overwrite: true);
                Notify("已导出 " + Path.GetFileName(path) + (message.Length > 0 ? " · " + message : ""));
            }
            finally
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        });
    }

    private void DismissExport_Click(object sender, RoutedEventArgs args) => ExportComplete.Visibility = Visibility.Collapsed;

    private void LocateExport_Click(object sender, RoutedEventArgs args)
    {
        if (LocateExport.Tag is not string path || !File.Exists(path))
        {
            Notify("导出的文件已移动，请重新选择保存位置。", true);
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"")
                { UseShellExecute = false });
        }
        catch (System.ComponentModel.Win32Exception) { Notify("无法打开文件夹，文件已保存在 " + path, true); }
    }

    private async Task FileOperation(string message, Func<CancellationToken, Task> operation)
    {
        using var task = _task = new CancellationTokenSource();
        _loading = true;
        WorkingLabel.Text = message;
        WorkingOverlay.Visibility = Visibility.Visible;
        UpdateControls();
        try
        {
            await operation(task.Token);
        }
        catch (OperationCanceledException) { Notify("操作已取消。"); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Notify(ex switch
            {
                CryptographicException => "研读文件无法加密或解密。请使用保存时的 Windows 账户并检查文件是否完整。",
                InvalidDataException invalid => invalid.Message,
                JsonException => "研读文件损坏或与当前版本不兼容。",
                IOException or UnauthorizedAccessException => "文件不可读写，请检查文件是否被占用，以及所在目录的权限。",
                _ => "未能处理此文档，请检查文件格式或尝试其他文档。"
            }, true);
        }
        finally
        {
            _task = null;
            _loading = false;
            WorkingOverlay.Visibility = Visibility.Collapsed;
            if (!_closing) UpdateControls();
        }
    }
}
