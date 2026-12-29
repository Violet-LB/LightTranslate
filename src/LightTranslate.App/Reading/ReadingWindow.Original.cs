using System.IO;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    private static bool IsLocalPdfPath(string path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
        !path.StartsWith(@"\\", StringComparison.Ordinal) &&
        string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    private static async Task<bool> HasMatchingPdfAsync(ReadingSnapshot saved, CancellationToken token)
    {
        var path = saved.Layout.SourcePath;
        if (saved.Layout.Kind != DocumentKind.Pdf || string.IsNullOrEmpty(saved.SourceDigest) ||
            !IsLocalPdfPath(path) || !File.Exists(path)) return false;
        try { return await ReadingFile.DigestAsync(path, token) == saved.SourceDigest; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
    }

    private async Task PickOriginalAsync(bool openMargins)
    {
        if (Busy || _snapshot is not { Layout.Kind: DocumentKind.Pdf } book) return;
        if (string.IsNullOrEmpty(book.SourceDigest))
        {
            Notify("存档缺少原件校验信息。可以单独打开原 PDF，当前文字和笔记仍保留。", true);
            return;
        }
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "原 PDF|*.pdf",
            Title = openMargins ? "恢复页边译注 · 选择同一份 PDF 原件" : "选择内容相同的 PDF 原件",
            AddToRecent = false,
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true && ReferenceEquals(_snapshot, book))
            await ReattachAsync(dialog.FileName, openMargins);
    }

    internal async Task ReattachAsync(string path, bool openMargins = false)
    {
        if (Busy || _snapshot is not { Layout.Kind: DocumentKind.Pdf } saved) return;
        if (!IsLocalPdfPath(path))
        {
            Notify("请将原 PDF 放在本机磁盘后重新选择。", true);
            return;
        }
        var candidate = saved with { Layout = saved.Layout with { SourcePath = path } };
        await FileOperation("正在核对 PDF 原件…", async token =>
        {
            if (!await HasMatchingPdfAsync(candidate, token))
            {
                Notify("这份 PDF 与保存时不一致，已保留原来的文字和笔记。", true);
                return;
            }
            token.ThrowIfCancellationRequested();
            if (_closing || !ReferenceEquals(_snapshot, saved)) return;
            PagePreview.Clear();
            Margins.Reset();
            _snapshot = candidate;
            _pdfAvailable = true;
            _peek = !openMargins;
            SetDirty();
            UpdateHeader();
            if (!openMargins) ApplyPanels();
        });

        if (_closing || !ReferenceEquals(_snapshot, candidate)) return;
        if (openMargins)
        {
            SetMargins(true);
            if (saved.Appearance.ActiveMargin is { } id &&
                PageNotes.Annotations.Any(n => n.IsMargin && n.Id == id && n.Page == Margins.CurrentPage))
            {
                _regionKey = AreaKey(id);
                DrawMarginPage(false);
            }
            Margins.RestorePosition(saved.Appearance.PdfPosition);
        }
        Notify((openMargins ? "已恢复页边译注。" : "已恢复原页。") +
            (AutoEnabled ? "新位置将随文献进度保存。" : "按 Ctrl+S 可记住新位置。"));
    }

    // 只考虑用户这次明确打开的 PDF。已有两份同内容存档时不判断它们的归属。
    internal static LibraryItem? FindMovedOriginal(IEnumerable<LibraryItem> entries, string path, string digest)
    {
        if (!IsLocalPdfPath(path) || string.IsNullOrEmpty(digest)) return null;
        var candidates = entries.Where(item => !item.IsNotebook && !item.Archived && item.Type == "PDF" &&
            item.Digest == digest).Take(2).ToArray();
        if (candidates.Length != 1 || candidates[0].IsCopy) return null;
        var previous = candidates[0].Location;
        if (!IsLocalPdfPath(previous) || string.Equals(path, previous, StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var drive = Path.GetPathRoot(previous);
            if (drive == null || new DriveInfo(drive).DriveType != DriveType.Fixed || !Directory.Exists(drive))
                return null;
            // File.Exists 不能区分“已移动”与“权限不足”，后者不能自动改绑。
            _ = File.GetAttributes(previous);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return candidates[0];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        return null;
    }
}
