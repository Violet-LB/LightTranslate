using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using LightTranslate.App;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

internal static class PageNoteChecks
{
    internal static void Run(ReadingWindow window, string folder, Action<bool, string> check, Action settle,
        Action<Button> click, Action<Task> finish, Action<Func<bool>, string> until)
    {
        var path = Path.Combine(folder, "Recall-example.pdf");
        CreateSource(path);
        finish(window.OpenAsync(path));
        var layout = window.Snapshot().Layout;
        check(layout.Blocks.Any(b => b.Kind == DocumentBlockKind.Table && !b.IsTranslatable) &&
            layout.Blocks.Any(b => b.Kind == DocumentBlockKind.Figure && !b.IsTranslatable) &&
            layout.Blocks.Any(b => b.Kind == DocumentBlockKind.Formula && !b.IsTranslatable),
            "正式解析器识别独立图片、三线表和公式");
        check(!layout.TranslatableBlocks.Any(b => b.Text.Contains("TP FP") || b.Text.Contains("90 10")),
            "表格数据不会进入翻译请求");
        click(window.PageNotesButton);
        until(() => window.PagePreview.Original.Source is not null, "批注原页");
        var preview = window.PagePreview;
        var editor = window.PageNotes;
        void ClickRegion(double x, double y, AnnotationKind kind, string comment)
        {
            if (kind == AnnotationKind.Character) preview.Letter.IsChecked = true;
            preview.RequestNote(new ScreenPoint(x, y), kind == AnnotationKind.Character);
            until(() => !window.Busy, "添加批注");
            check(editor.Active?.Kind == kind && editor.Active.Image.Length > 60, "在 PDF 原页捕获" + kind + " / " + window.Status.Text);
            editor.Comment.Text = comment;
            settle();
        }
        ClickRegion(180, 194, AnnotationKind.Figure, "两个分类器的准确率都是 90%。只看总分，无法判断少数类有没有被识别。");
        editor.Label.Text = "图 1　准确率相同，召回率不同";
        ClickRegion(241, 331, AnnotationKind.Table, "模型 A 漏掉全部 10 个正例。模型 B 多检出 8 个正例，也多报了 8 个假阳性。");
        editor.Label.Text = "表 1　回到计数核对";
        settle();
        ReadingWorkspaceChecks.Capture(window, "original-annotation");
        var previousWidth = window.Width;
        var previousHeight = window.Height;
        window.Width = 880;
        window.Height = 570;
        settle();
        check(editor.Feishu.IsVisible && editor.Feishu.ActualWidth > 80 && editor.Feishu.TranslatePoint(new Point(), editor).X > 5,
            "紧凑笔记区仍可导出飞书版");
        ReadingWorkspaceChecks.Capture(window, "notebook-narrow");
        window.Width = previousWidth;
        window.Height = previousHeight;
        settle();
        editor.NoteFilter.Text = "表格 假阳性";
        settle();
        check(editor.Entries.Items.Count == 1 && editor.Annotations.Count == 2, "原页笔记按类型与关键词查找不改变源集合");
        editor.NoteFilter.Text = "无匹配";
        settle();
        check(editor.Entries.Items.Count == 0 && editor.Empty.IsVisible, "原页笔记筛选无结果提示");
        click(editor.ResetFilter);
        check(editor.Entries.Items.Count == 2 && editor.Active?.Kind == AnnotationKind.Table, "清空筛选保留编辑位置");
        var originalData = new DataObject();
        originalData.SetData("PNG", new MemoryStream(editor.Annotations.First().Image, false));
        check(editor.NoteTools.TryPaste(true, originalData), "原页批注单独粘贴配图");
        finish(editor.NoteTools.Import);
        var attached = editor.Active!.Markup?.Pictures.Single();
        check(attached != null && editor.NoteTools.Photo.Source != null, "原图与配图分开显示");
        var initialText = editor.Comment.Text;
        editor.Comment.Text = @"\begin{aligned}R &= \frac{8}{10}\end{aligned}";
        until(() => editor.FormulaPreview.IsVisible && editor.FormulaPreview.RenderedFormulaCount == 1, "原页笔记直接预览多行公式环境");
        editor.Comment.Text = initialText;
        check(!editor.FormulaPreview.IsVisible, "恢复普通批注立即清理公式");
        var prior = editor.Active!;
        click(editor.Recrop);
        check(editor.Recropping == prior.Id && preview.Region.IsChecked == true, "重裁定位当前图文并切到框选");
        preview.RequestArea(new ScreenPoint(65, 301), new ScreenPoint(490, 408));
        until(() => !window.Busy, "重新截取表格");
        check(editor.Active?.Id == prior.Id && editor.Active.Comment == prior.Comment &&
            editor.Active.Bounds.Width == 425 && editor.Annotations.Count == 2, "重裁只改图片与坐标");
        editor.Comment.Text += " 保留新编辑。";
        click(editor.UndoCrop);
        check(editor.Active!.Image.SequenceEqual(prior.Image) && editor.Active.Bounds == prior.Bounds &&
            editor.Active.Comment.EndsWith("保留新编辑。"), "撤销重裁不回退之后的评论");
        check(editor.Active.Markup?.Pictures.Single().Id == attached?.Id, "重裁和撤销重裁保留外加配图");
        click(editor.NoteTools.Remove);
        check(editor.Active.Markup == null && editor.Active.Image.SequenceEqual(prior.Image), "只移出配图，保留原截图");
        editor.Comment.Text = prior.Comment;
        ClickRegion(210, 480, AnnotationKind.Equation, "召回率的分母是真实正例总数。模型 B 的召回率是 8 / 10 = 80%。");
        using (var equation = SkiaSharp.SKBitmap.Decode(editor.Active!.Image))
        {
            check(Enumerable.Range(0, equation.Width).All(x =>
                equation.GetPixel(x, equation.Height - 1).Red > 240), "公式图底边有留白，括号不被裁断");
        }
        editor.Label.Text = "公式　召回率的分母";
        using (var pdf = PdfDocument.Open(path))
        {
            var letter = pdf.GetPage(1).Letters.Last(l => l.Value == "R");
            preview.Letter.IsChecked = true;
            preview.ShowHover(new Point((letter.GlyphRectangle.Left + letter.GlyphRectangle.Right) / 2 * preview.Overlay.ActualWidth / 612,
                (792 - (letter.GlyphRectangle.Bottom + letter.GlyphRectangle.Top) / 2) * preview.Overlay.ActualHeight / 792));
            settle();
            check(preview.Lens.IsVisible && preview.LensBrush.ImageSource is not null, "单字符模式使用原页像素放大镜");
            ClickRegion((letter.GlyphRectangle.Left + letter.GlyphRectangle.Right) / 2,
                792 - (letter.GlyphRectangle.Bottom + letter.GlyphRectangle.Top) / 2,
                AnnotationKind.Character, "这里的 R 代表召回率，不能读作相关系数。");
        }
        check(editor.Active?.Quote == "R", "字形命中准确的 R，不扩展为单词或整段");
        ReadingWorkspaceChecks.Capture(window, "original-letter");
        click(editor.ToggleIndex);
        settle();
        check(editor.FilterBar.IsVisible && !editor.Editor.IsVisible, "可打开原页笔记索引");
        ReadingWorkspaceChecks.Capture(window, "note-index");
        editor.OnlyTable.IsChecked = true;
        editor.OnlyTable.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        settle();
        check(editor.Filtered.Length == 1 && editor.Filtered[0].Kind == AnnotationKind.Table, "只列出表格");
        var picker = new NotebookExportWindow(window.Snapshot(), editor.Active, editor.Filtered, true)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false,
            Left = -18000, Top = -18000
        };
        picker.Show();
        settle();
        check(picker.IsFeishu && picker.Selected.Annotations.Count == 1 &&
              picker.Selected.Annotations[0].Kind == AnnotationKind.Table && picker.Extension == ".docx", "筛选的笔记默认导出为飞书版");
        picker.Current.IsChecked = true;
        settle();
        check(picker.Selected.Annotations.Count == 1 && picker.Selected.Annotations[0].Kind == AnnotationKind.Character,
            "只导出正在编辑的笔记");
        picker.Entire.IsChecked = true;
        settle();
        check(picker.Selected.Annotations.Count == 4, "可恢复整篇笔记范围");
        ReadingWorkspaceChecks.Capture(picker, "export-preview");
        picker.Width = picker.MinWidth;
        picker.Height = picker.MinHeight;
        settle();
        ReadingWorkspaceChecks.Capture(picker, "export-narrow");
        picker.Markdown.IsChecked = true;
        settle();
        check(picker.Extension == ".md" && !picker.IsFeishu, "格式切换同步预览");
        picker.Close();
        click(editor.ToggleIndex);
        preview.Region.IsChecked = true;
        preview.ShowHover(new Point());
        preview.RequestArea(new ScreenPoint(481, 405), new ScreenPoint(68, 307));
        until(() => !window.Busy, "反向框选");
        check(editor.Active?.Kind == AnnotationKind.Area && editor.Active.Bounds.Width == 413, "可反向框选原件");
        click(editor.Remove);
        check(editor.Annotations.Count == 4, "移除原页笔记");
        click(editor.Undo);
        check(editor.Annotations.Count == 5, "撤销原页笔记的移除");
        click(editor.Remove);
        var notes = window.Snapshot();
        check(notes.Annotations.Count == 4 && notes.Annotations.All(n => n.Comment.Length > 0),
            "四种原页批注独立保存");
        check(preview.Marks.Children.Count == 8, "四处标记与编号可见");
        var saved = Path.Combine(folder, "annotations.qyread");
        finish(window.SaveToAsync(saved));
        finish(window.OpenAsync(saved));
        check(window.Snapshot().Annotations.Select(n => n.Id).SequenceEqual(notes.Annotations.Select(n => n.Id)),
            "研读文件恢复原页笔记");
        check(window.Snapshot().Annotations[0].Image.SequenceEqual(notes.Annotations[0].Image),
            "裁图加密保存后保持不变");
        var root = Path.Combine(folder, "原页笔记示例");
        foreach (var ext in new[] { ".md", ".docx", ".pdf" })
        {
            finish(window.ExportToAsync(root + ext, "Notes"));
            check(window.Status.Text.StartsWith("已导出") && File.Exists(root + ext), "导出笔记 " + ext + " / " + window.Status.Text);
        }
        // 唯一的飞书教学文件只来源于本测试生成的纸面，不接触本机词库、凭据或用户文稿。
        var record = Path.Combine(folder, "轻译研读样例-准确率与召回率.docx");
        var excerpt = layout.Blocks.First(b => b.Text.Contains("denominator", StringComparison.OrdinalIgnoreCase));
        var classroom = notes with
        {
            IsExample = true,
            Layout = layout with
            {
                Title = "准确率与召回率",
                SourcePath = "Recall-example.pdf",
                Blocks = layout.Blocks.Select(b => b.Id == excerpt.Id ? b with
                {
                    Translation = "在正例总数固定时，每多识别一个真正例，就会少漏掉一个正例。",
                    Status = DocumentBlockStatus.Done
                } : b).ToArray()
            },
            Annotations = notes.Annotations.Select(a => a.Kind == AnnotationKind.Equation
                ? a with { Comment = "模型 B 在 10 个正例中识别出 8 个，另外 2 个为假负例。\n$$R_B = \\frac{8}{8+2}=0.8$$" }
                : a).ToArray(),
            Notes = [new(excerpt.Id, "方法", "核对召回率时，先确认分母是真实正例数。")],
            Glossary = [new("accuracy", "准确率"), new("recall", "召回率")]
        };
        finish(window.WriteNotebookAsync(record, classroom, true));
        check(window.Status.Text.StartsWith("已导出") && File.Exists(record), "导出飞书样例 " + window.Status.Text);
        check(window.ExportComplete.IsVisible, "飞书版在本地给出导入提示");
        ReadingWorkspaceChecks.Capture(window, "export-ready");
        window.ExportComplete.Visibility = Visibility.Collapsed;
        using (var archive = ZipFile.OpenRead(record))
        {
            var body = XDocument.Load(archive.GetEntry("word/document.xml")!.Open());
            var doc = body.ToString();
            var media = archive.Entries.Where(e => e.FullName.StartsWith("word/media/")).ToArray();
            check(!doc.Contains(folder) && !doc.Contains("Users\\") && !doc.Contains("file:") &&
                !archive.Entries.Any(entry => entry.Name.StartsWith("footer")), "飞书笔记不依赖本地路径或页脚");
            check(doc.Contains("Heading1") && doc.Contains("Heading2") && doc.Contains("原页笔记") &&
                doc.Contains("段落摘录") && doc.Contains("分母是真实正例数") && doc.Contains("本文术语"), "章节和段落可编辑");
            check(media.Length == 5 && body.Descendants().Count(x => x.Name.LocalName == "inline") == 5 &&
                doc.Contains("R_B") && !doc.Contains("wp:anchor"), "四张原页选区与一条新公式均内嵌");
            for (var i = 0; i < 3; ++i)
            {
                using var bytes = new MemoryStream();
                using (var stream = media[i].Open()) stream.CopyTo(bytes);
                check(bytes.ToArray().SequenceEqual(notes.Annotations[i].Image), "原图表公式按顺序无损嵌入");
            }
            using var formula = SkiaSharp.SKBitmap.Decode(media[3].Open());
            check(formula.Width > 80 && formula.Height > 40 &&
                formula.Pixels.Count(p => p.Red < 100 && p.Alpha > 0) > 100, "手写公式图像存在有效字形");
        }
        var markdown = File.ReadAllText(root + ".md");
        check(markdown.Contains("#page=1") && !markdown.Contains(folder) && markdown.Contains("字符 R"), "Markdown 来源与原字母");
        var pictures = System.Text.RegularExpressions.Regex.Matches(markdown, @"!\[[^\]]+\]\(([^)]+\.png)\)");
        check(pictures.Count == 4 && pictures.All(m => File.Exists(Path.Combine(folder, Uri.UnescapeDataString(m.Groups[1].Value)))),
            "Markdown 四张原图相对链接可解析");
        using (var archive = ZipFile.OpenRead(root + ".docx"))
        {
            var body = XDocument.Load(archive.GetEntry("word/document.xml")!.Open());
            check(archive.Entries.Count(e => e.FullName.StartsWith("word/media/")) == 4 &&
                body.Descendants().Count(e => e.Name.LocalName == "drawing") == 4,
                "Word 四张图片全部内嵌");
            check(body.Root!.Value.Contains("少数类") && body.Root.Value.Contains("字符 R"),
                "Word 笔记为可编辑段落");
        }
        using var exported = PdfDocument.Open(root + ".pdf");
        var pages = exported.GetPages().ToList();
        check(pages.Sum(p => p.NumberOfImages) == 4 &&
              string.Concat(pages.Select(p => p.Text)).Contains("分母"), "PDF 保留四幅插图和中文文字层");
        finish(window.OpenAsync(path));
        var actual = window.Snapshot().Layout;
        check(actual.SourcePath == path && actual.Kind == DocumentKind.Pdf, "教学样例可以经正式 PDF 读取器重新打开");
        File.WriteAllLines(Path.Combine(folder, "extraction.txt"), actual.Blocks.Select(b =>
            $"{b.Kind} {b.Rect.X:F0} {b.Rect.Y:F0} {b.Rect.Width:F0} {b.Rect.Height:F0} {ReadingGuide.Snippet(b.Text)}"));
        click(window.PageNotesButton);
        until(() => preview.Original.Source is not null, "实际 PDF 批注");
        preview.RequestArea(new ScreenPoint(68, 309), new ScreenPoint(480, 401));
        until(() => !window.Busy, "实际 PDF 截取表格");
        check(editor.Active?.Kind == AnnotationKind.Area && editor.Active.Image.Length > 80, "原件自定义取图");
        editor.Label.Text = "表 1　分类结果";
        editor.Comment.Text = "用真正例与假负例计算召回率。";
        settle();
        ReadingWorkspaceChecks.Capture(window, "actual-selection");
    }

    // 自制教材页。只给出原 PDF，分块与几何全部由正常导入链路取得。
    private static void CreateSource(string path)
    {
        var builder = new PdfDocumentBuilder();
        builder.IncludeDocumentInformation = true;
        builder.DocumentInformation.Title = "Accuracy and Recall";
        var normal = builder.AddStandard14Font(Standard14Font.Helvetica);
        var bold = builder.AddStandard14Font(Standard14Font.HelveticaBold);
        var page = builder.AddPage(612, 792);
        void Text(string text, double x, double top, int size = 12, bool strong = false) =>
            page.AddText(text, size, new PdfPoint(x, 792 - top), strong ? bold : normal);
        void Line(double x1, double y1, double x2, double y2, double weight = 1) =>
            page.DrawLine(new PdfPoint(x1, 792 - y1), new PdfPoint(x2, 792 - y2), weight);
        Text("Accuracy and Recall", 66, 68, 25, true);
        Text("A worked example using hypothetical counts", 67, 96, 14);
        Line(67, 115, 545, 115);
        Text("Accuracy", 78, 158, 12, true);
        Text("Recall", 78, 204, 12, true);
        Text("A", 157, 151, 10); Text("B", 157, 170, 10);
        Text("A", 157, 197, 10); Text("B", 157, 216, 10);
        Line(178, 147, 448, 147, 8); Line(178, 166, 448, 166, 8);
        Line(178, 212, 418, 212, 8);
        Text("90%", 457, 151, 11); Text("90%", 457, 170, 11);
        Text("0%", 185, 197, 11); Text("80%", 428, 216, 11);
        Text("Figure 1. The same accuracy can hide different errors.", 70, 250, 12);
        Text("Table 1. Counts for two classifiers on the same 100 samples.", 70, 298);
        Line(70, 311, 478, 311);
        foreach (var (title, x) in new[] { ("Model", 80), ("TP", 168), ("FP", 245), ("TN", 323), ("FN", 413) })
            Text(title, x, 331, 12, true);
        Line(70, 342, 478, 342, 0.55);
        foreach (var (a, b, x) in new[] { ("A", "B", 80), ("0", "8", 168), ("0", "8", 245), ("90", "82", 323), ("10", "2", 413) })
        {
            Text(a, x, 364); Text(b, x, 386);
        }
        Line(70, 398, 478, 398);
        Text("Every true positive replaces a missed positive in the denominator.", 70, 443);
        Text("R = TP / (TP + FN)", 132, 493, 19, true);
        Text("R denotes recall in this example.", 70, 555);
        Text("Values are illustrative. This is not an experimental result.", 70, 713, 10);
        File.WriteAllBytes(path, builder.Build());
    }
}
