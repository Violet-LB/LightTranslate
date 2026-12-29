using System.IO;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    private async Task PickLibraryFilesAsync()
    {
        if (Busy || Library is null || Library.Paused) return;
        var picker = new OpenFileDialog
        {
            Title = "批量导入文献 · 只在本机解析，不翻译",
            Filter = "文献与存档|*.pdf;*.md;*.markdown;*.qyread", Multiselect = true,
            AddToRecent = false, CheckFileExists = true
        };
        if (picker.ShowDialog(this) == true) await ImportLibraryAsync(picker.FileNames);
    }

    internal async Task ImportLibraryAsync(IReadOnlyList<string> paths,string? targetTopic=null)
    {
        if (Busy || Library is null || Library.Paused || paths.Count == 0) return;
        var topic=targetTopic ?? (Home.Shelf.IsVisible ? Home.Shelf.ImportTopic : "");
        if (_needsCommit && AutoEnabled && !await CommitAsync()) return;
        var added = 0;
        var duplicates = 0;
        var failures = new List<string>();
        var processed = 0;
        await FileOperation("正在读取本机索引…", async token =>
        {
            var list = await Task.Run(Library.List, token);
            var digests = list.Where(i => i.Digest.Length > 0 && !i.Archived).Select(i => i.Digest).ToHashSet();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                if (_closing || Library.Paused) break;
                WorkingLabel.Text = $"正在本机导入   {processed + 1} / {paths.Count}\n{Path.GetFileName(path)}";
                try
                {
                    if (!seen.Add(path)) { duplicates++; continue; }
                    var extension = Path.GetExtension(path).ToLowerInvariant();
                    ReadingSnapshot doc;
                    if (ReadingFile.IsReadingFile(path))
                    {
                        // 研读存档即使指向同一篇论文，也可能有独立的批注，不能按 PDF 判重。
                        doc = await ReadingFile.LoadAsync(path, token);
                    }
                    else
                    {
                        if (extension is not (".pdf" or ".md" or ".markdown")) { failures.Add(Path.GetFileName(path)); continue; }
                        var digest = await ReadingFile.DigestAsync(path, token);
                        if (digests.Contains(digest)) { duplicates++; continue; }
                        var input = await _services.Translator.ReadAsync(path, token);
                        if (input.Layout is not { } layout || await ReadingFile.DigestAsync(path, token) != digest)
                        { failures.Add(Path.GetFileName(path)); continue; }
                        var readable = ReadingGuide.EnsureReadablePages(layout);
                        var first = ReadingGuide.VisibleBlocks(readable).FirstOrDefault();
                        if (first is null) { failures.Add(Path.GetFileName(path)); continue; }
                        doc = new ReadingSnapshot { Layout = readable, CurrentBlockId = first.Id, SourceDigest = digest, Appearance = new ReadingAppearance { PdfMargins = readable.Kind == LightTranslate.Core.Documents.DocumentKind.Pdf } };
                    }
                    if (Library.Paused) break;
                    await Task.Run(() => Library.Save(new StudyData(doc, null), null, true, token,topic), token);
                    if (doc.SourceDigest.Length > 0) digests.Add(doc.SourceDigest);
                    added++;
                }
                catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
                { failures.Add(Path.GetFileName(path)); }
                finally { processed++; }
            }
        });
        if (_closing) return;
        var summary = $"已入库 {added} 篇　重复 {duplicates} 篇　未导入 {paths.Count - added - duplicates} 篇";
        if (failures.Count > 0) summary += "　请检查 " + string.Join("、", failures.Take(4));
        if (Home.IsVisible)
        {
            await ShowShelfAsync(false,topic.Length>0 ? topic : null);
            Home.Shelf.Status.Text = summary;
            Home.Shelf.Status.ToolTip = string.Join("\n", failures);
        }
        else Notify(summary);
    }
}
