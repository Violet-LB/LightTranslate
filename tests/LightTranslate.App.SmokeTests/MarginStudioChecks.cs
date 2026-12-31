using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using LightTranslate.App;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Text;
using LightTranslate.Infrastructure.Documents;
using LightTranslate.Infrastructure.Reading;
using LightTranslate.Infrastructure.Translation;

internal static class MarginStudioChecks
{
    private const string Paragraph = @"两个分类器的准确率都是 $90\%$。比较召回率时，分母只有实际正例：
$$\mathrm{Recall}=\frac{TP}{TP+FN}$$";
    private const string Comment = @"模型 B 找到了 8 个正例，$R_B=\frac{8}{10}$。";
    private const string Caption = "同样的准确率下，两个模型的召回率相差 80 个百分点。";

    internal static void Run(Action<bool, string> check, Action pump, Action<bool> theme)
    {
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        theme(false);
        var output = Path.GetFullPath("artifacts/reading-qa/studio/" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        Console.WriteLine($"STUDIO_OUTPUT={output}");
        var store = new StudyLibrary(Path.Combine(output, "store"));
        var fake = new MarginChecks.OfflineModel();
        var registry = new DocumentReaderRegistry();
        var options = new TranslationServiceOptions { ApiKey = "fake-only", Model = "本地演示" };
        var services = new ReadingServices(new DocumentTranslator(registry.Readers, fake, () => options),
            registry.PageRenderer, new DocumentExportService([new MarkdownDocumentExporter()]),
            new ReadingAssistant(fake, () => options), () => options, () => new(), () => 0, _ => { }, Library: store);
        var w = new ReadingWindow(services)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -22000,
            Top = -22000,
            Width = 1510,
            Height = 960
        };
        var m = w.Margins;
        var tools = m.NoteTools;
        void Settle() { pump(); w.UpdateLayout(); pump(); w.UpdateLayout(); }
        void Wait(Func<bool> condition, string label)
        {
            var sw = Stopwatch.StartNew();
            while (!condition() && sw.Elapsed.TotalSeconds < 20) { pump(); Thread.Sleep(8); }
            Settle();
            check(condition(), label + " " + w.Status.Text);
        }
        void Finish(Task task)
        {
            Wait(() => task.IsCompleted, "等待本机操作结束");
            task.GetAwaiter().GetResult();
        }
        void Click(Button b)
        {
            check(b.IsEnabled && b.IsVisible, "控件应可用 " + b.Name);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
        }
        bool Paste(bool preferText, DataObject input)
        {
            var result = tools.TryPaste(preferText, input);
            Finish(tools.Import);
            return result;
        }
        void Pick(DocumentBlock block)
        {
            m.SelectAt(new(block.Rect.CenterX, block.Rect.CenterY));
            Settle();
            check(m.Selected?.Key == block.Id, "选中指定段落");
        }
        void Capture(string name)
        {
            Settle();
            ReadingWorkspaceChecks.Capture(w, name);
        }
        try
        {
            w.Show();
            Settle();
            Finish(w.OpenAsync(Path.GetFullPath("tests/assets/paper-margins.pdf")));
            var book = w.Snapshot();
            var page = book.Layout.Blocks.Where(b => b.PageNumber == 1).ToArray();
            var lead = page.Single(b => b.Kind == DocumentBlockKind.Abstract);
            var caption = page.Single(b => b.Kind == DocumentBlockKind.FigureCaption);
            var figure = page.Single(b => b.Kind == DocumentBlockKind.Figure);
            var translated = book.Layout.WithBlocks([
                lead with { Translation = Paragraph, Status = DocumentBlockStatus.Done },
                caption with { Translation = "图 1　上图比较准确率，下图比较被检出的正例比例。", Status = DocumentBlockStatus.Done }
            ]);
            Finish(w.LoadTransferredAsync(book with
            {
                Layout = translated,
                Appearance = new ReadingAppearance { PdfMargins = true }
            }));
            Wait(() => m.IsVisible && m.Original.Source != null && m.TextLayer.Rows.Count > 5, "显示原文、选文层");
            Pick(lead);
            check(m.Translated.RenderedFormulaCount == 2 && m.Translated.FallbackFormulaCount == 0,
                "译注区同时显示行内百分比和独立分式");
            Click(m.FormulaSource);
            check(w.PictureDetail.IsOpen && w.PictureDetail.AnnotateCopy.IsVisible &&
                w.PictureDetail.Artwork.Source is BitmapSource { PixelWidth: > 100, PixelHeight: > 80 },
                "可查看对应原文的像素，不重建缺损的公式");
            w.PictureDetail.Close();
            Settle();
            check(w.Snapshot().Notes.Count == 0, "核对原式不会创建空笔记");
            var shot = new PdfAnnotationService(registry.PageRenderer)
                .CaptureAsync(book.Layout, 1, figure.Rect, AnnotationKind.Figure, "", default);
            Finish(shot);
            var bytes = shot.Result.Image;
            var data = new DataObject();
            data.SetData("PNG", new MemoryStream(bytes, false));
            check(Paste(true, data), "只粘图即可创建笔记 " + tools.Hint.Text);
            check(w.Snapshot().Notes.Single().Markup?.Pictures.Count == 1 && m.Comment.Text == "", "纯图笔记已保留");
            var original = tools.Value.Pictures.Single();
            check(original.Original == null && original.Strokes == null && original.Preview.Length > 500, "原图不重复入库");
            data.SetText("同时含文字时保留原始文本粘贴");
            check(!Paste(true, data) && tools.Value.Pictures.Count == 1, "文字和图片共存的默认行为");
            check(Paste(false, data) && tools.Value.Pictures.Count == 2, "可以显式改用剪贴板图片");
            var bitmap = new DataObject();
            bitmap.SetImage(NoteThumbnail.Read(bytes, 750, 400));
            check(Paste(true, bitmap) && tools.Value.Pictures.Count == 3, "Windows 位图粘贴");
            var previousOrder = tools.Value.Pictures.ToArray();
            tools.MovePhoto(-1);
            check(tools.Value.Pictures[1].Id == previousOrder[2].Id && tools.Value.Pictures[2].Id == previousOrder[1].Id,
                "移动图片时图注和笔迹一同移动");
            tools.MovePhoto(1);
            check(tools.Value.Pictures.SequenceEqual(previousOrder), "移回原位置");
            Click(tools.Prev);
            Click(tools.Remove);
            check(tools.Value.Pictures.Count == 2, "移出图片");
            Click(tools.Restore);
            check(tools.Value.Pictures.Count == 3, "撤销移出");
            Click(tools.Remove);
            Click(tools.Remove);
            check(tools.Value.Pictures.Single().Id == original.Id, "移出后首图不变");
            var broken = new DataObject();
            broken.SetData("PNG", new MemoryStream([1, 8, 6, 9]));
            check(Paste(false, broken) && tools.Hint.IsVisible && tools.Value.Pictures.Count == 1, "错误图片不能污染现有内容");
            Click(tools.Marks.Children.OfType<Button>().Single(b => Equals(b.Tag, MarginColor.Teal)));
            Click(tools.Marks.Children.OfType<Button>().Single(b => Equals(b.Tag, MarginSymbol.Star)));
            check(tools.Value is { Color: MarginColor.Teal, Symbol: MarginSymbol.Star }, "颜色和记号互不覆盖");
            Click(m.Write);
            m.Comment.Text = Comment;
            Wait(() => m.NoteMath.RenderedFormulaCount == 1, "笔记公式预览");
            m.Comment.Text = "~~~math\nR_B=0.8\n~~~";
            Wait(() => m.NoteMath.Text == m.Comment.Text && m.NoteMath.RenderedFormulaCount == 1, "纯数字围栏的笔记预览");
            m.Comment.Text = Comment;
            Wait(() => m.NoteMath.Text == Comment && m.NoteMath.RenderedFormulaCount == 1, "切换公式后预览与正文同步");
            var noteImage = ExerciseSketch(original, check, pump);
            var target = Path.Combine(output, "marked.png");
            Finish(MarginImageReader.SavePreviewAsync(target, noteImage, default));
            check(File.ReadAllBytes(target).SequenceEqual(noteImage.Preview), "单图导出只包含带笔迹预览");
            var package = PlainTextCopy.PicturePackage(noteImage.Preview);
            check(!package.ContainsText() && package.ContainsImage() && !package.ContainsFileDropList() &&
                package.GetData("PNG") is MemoryStream raw && raw.ToArray().SequenceEqual(noteImage.Preview),
                "复制图包保留笔迹且不带笔记、路径或图注");
            check(tools.Change(tools.Value with { Pictures = [noteImage] }), "回写圈画与图注");
            m.NoteScroll.ScrollToEnd();
            Capture("studio-annotated");
            Click(m.StayOpen);
            Pick(caption);
            check(tools.Value.IsEmpty && !tools.Gallery.IsVisible && m.Comment.Text == "", "切换目标不串图、不串色");
            Pick(lead);
            check(tools.Value.Pictures.Single().Caption == Caption && m.Comment.Text == Comment, "切回原段后笔记完整");
            m.NoteScroll.ScrollToTop();
            Capture("studio-translation");
            theme(true);
            m.NoteScroll.ScrollToEnd();
            Capture("studio-night");
            theme(false);
            w.Width = 870;
            w.Height = 610;
            Settle();
            Click(m.Write);
            m.NoteScroll.ScrollToEnd();
            Capture("studio-narrow");
            check(m.Note.ActualWidth > 180 && m.NoteScroll.ScrollableWidth == 0, "窄窗口不能横向裁切笔记");
            w.Width = 1510;
            w.Height = 960;
            Settle();
            m.Viewport.ScrollToHome();
            Settle();
            var row = m.TextLayer.Rows.First(r => string.Concat(r.Glyphs.Select(g => g.Text)).Contains("Twoclassifiers"));
            var at = string.Concat(row.Glyphs.Select(g => g.Text)).IndexOf("Two", StringComparison.Ordinal);
            Point Position(int i, double fraction)
            {
                var g = row.Glyphs[i].Bounds;
                var paper = book.Layout.Pages[0];
                return new((g.X + g.Width * fraction) * (m.Paper.Width - 2) / paper.Width,
                    g.CenterY * (m.Paper.Height - 2) / paper.Height);
            }
            void SelectWords()
            {
                m.Viewport.Focus();
                m.BeginGesture(Position(at, .1), false, false);
                m.ExtendGesture(Position(at + 13, .9));
                m.EndGesture(Position(at + 13, .9));
                Settle();
            }
            SelectWords();
            check(m.TextSelection?.Text == "Two classifiers" && m.QuickMarks.IsVisible, "单行选文显示色盘");
            Capture("studio-selection");
            Click(m.QuickMarks.Children.OfType<Button>().Single(b => Equals(b.Tag, MarginColor.Amber)));
            Wait(() => !w.Busy && w.Snapshot().Annotations.Count == 1, "选文一键高亮保存");
            check(w.Snapshot().Annotations.Single().Markup?.Color == MarginColor.Amber, "记录所选颜色");
            SelectWords();
            Finish(w.MarkTextAsync(MarginColor.Coral));
            check(w.Snapshot().Annotations.Count == 1 && w.Snapshot().Annotations.Single().Markup?.Color == MarginColor.Coral,
                "相同选文改色不复制笔记");
            check(Paste(false, data) && tools.Value.Pictures.Count == 1, "向选文笔记粘图");
            Click(m.Underline);
            check(tools.Value.UnderlineOnly && m.Boxes.Children.OfType<System.Windows.Shapes.Path>().Count() == 1 &&
                m.Boxes.Children.OfType<System.Windows.Shapes.Path>().Single().StrokeThickness >= 1.5,
                "选文切换为无底色下划线，不遮住图中文字");
            check(w.Snapshot().Annotations.Single().Markup?.Pictures.Count == 1, "改为下划线时保留配图");
            Click(tools.Marks.Children.OfType<Button>().Single(b => Equals(b.Tag, MarginSymbol.Question)));
            m.Comment.Text = "这两个模型在同一组样本上评估吗？";
            var annotated = w.Snapshot().Annotations.Single();
            check(annotated.Markup?.Symbol == MarginSymbol.Question && annotated.Image.Length > 0 &&
                !annotated.Image.SequenceEqual(annotated.Markup.Pictures.Single().Preview), "保留截图和外加图片");
            Click(m.SwitchLane);
            Capture("studio-both");
            Click(m.NoteIndex);
            check(w.NoteFilter.IsVisible && w.Links.Items.Count == 2 && w.FilterNotes.IsChecked == true,
                "笔记索引包含段落和精确选文");
            w.NoteFilter.SelectedIndex = 2;
            Settle();
            check(w.Links.Items.Count == 1 && ((ReaderLink)w.Links.Items[0]).AreaId == null, "筛选重点");
            w.Links.SelectedIndex = 0;
            Settle();
            check(m.Selected?.Key == lead.Id && tools.Value.Symbol == MarginSymbol.Star, "同一段落从选文返回整段");
            w.NoteFilter.SelectedIndex = 3;
            Settle();
            check(w.Links.Items.Count == 1 && ((ReaderLink)w.Links.Items[0]).AreaId == annotated.Id, "筛选疑问");
            w.Links.SelectedIndex = 0;
            Settle();
            check(m.Selected?.Label == annotated.Label && m.Comment.Text == annotated.Comment, "直接跳到已着色选文");
            w.NoteFilter.SelectedIndex = 1;
            check(w.Links.Items.Count == 2, "配图筛选包含原页和段落笔记");
            w.NoteFilter.SelectedIndex = 5 + (int)MarginColor.Coral - 1;
            check(w.Links.Items.Count == 1 && ((ReaderLink)w.Links.Items[0]).AreaId == annotated.Id, "按颜色筛选");
            w.NoteFilter.SelectedIndex = 0;
            w.Search.Text = "80 个百分点";
            Wait(() => w.Links.Items.Count == 1, "按图片说明定位笔记");
            check(((ReaderLink)w.Links.Items[0]).Row.Block.Id == lead.Id && w.FilterNotes.IsChecked == true, "图注搜索保留笔记范围");
            var export = w.NoteExportPreview(w.Snapshot(), false);
            export.Left = -21000;
            export.Top = -21000;
            export.ShowInTaskbar = export.ShowActivated = false;
            export.WindowStartupLocation = WindowStartupLocation.Manual;
            export.Show();
            Settle();
            check(export.Selected.Annotations.Count == 0 && export.Selected.Notes.Single().BlockId == lead.Id &&
                export.Selected.Glossary.Count == 0 && export.Summary.Text.Contains("1 张配图"), "索引筛选只导出命中的段落及其配图");
            export.KeepPictures.IsChecked = false;
            export.Rebuild();
            check(export.Selected.Notes.Single().Markup is { Pictures.Count: 0, Symbol: MarginSymbol.Star } &&
                !NotebookExport.Contents(export.Selected).Any(p => p.Png != null || p.Text.Contains(Caption)), "可以在预览中排除配图和图注");
            export.Entire.IsChecked = true;
            export.KeepPictures.IsChecked = true;
            export.Rebuild();
            Settle();
            check(export.Selected.Notes.Single().Markup?.Pictures.Count == 1 &&
                export.Selected.Annotations.Single().Markup?.Pictures.Count == 1, "筛选不会改写原始图片");
            ReadingWorkspaceChecks.Capture(export, "studio-export");
            export.Close();
            w.Search.Clear();
            Wait(() => w.Links.Items.Count == 2, "撤销过滤条件");
            Capture("studio-index");
            Click(m.Outline);
            Finish(w.CommitAsync(true));
            var saved = store.Load(w.CurrentItem!.Id).Paper!;
            check(saved.Notes.Single().Markup?.Pictures.Single().Strokes?.Length > 0 &&
                saved.Annotations.Single().Markup?.Pictures.Single().Preview.Length > 0, "自动保存的数据可重开");
            var path = Path.Combine(output, "paper.qyread");
            Finish(ReadingFile.SaveAsync(path, saved, default));
            var restored = ReadingFile.LoadAsync(path, default);
            Finish(restored);
            check(restored.Result.Annotations.Single().Markup?.UnderlineOnly == true, "下划线样式可随档案重开");
            check(restored.Result.Notes.Single().Markup!.Pictures.Single().Preview.SequenceEqual(noteImage.Preview),
                "研读文件中预览图逐字节往返");
            Finish(w.LoadTransferredAsync(restored.Result));
            Wait(() => m.IsVisible && m.Original.Source != null, "重新打开已保存的图文笔记");
            Pick(lead);
            check(tools.Value.Pictures.Single().Strokes!.SequenceEqual(noteImage.Strokes!), "重开后笔迹一致");
            check(fake.Sources.Count == 0, "以上编辑在本机完成");
            Export(output, w, saved, Finish, check);
            // 人为推迟解码，覆盖粘图时换段、同段连续粘图以及粘贴后马上保存。
            using (var release = new ManualResetEventSlim())
            {
                tools.StartImport(new MarginImageCodec.Batch(1, () =>
                {
                    if (!release.Wait(5000)) throw new TimeoutException();
                    return [original with { Id = Guid.NewGuid() }];
                }));
                check(!tools.Import.IsCompleted && tools.ImportStatus.IsVisible, "导入中不阻塞界面");
                Pick(caption);
                release.Set();
                Finish(tools.Import);
                check(tools.Value.IsEmpty && w.Snapshot().Notes.Count == 1, "迟到的图片不能写到新段落");
                Pick(lead);
            }
            var syncPath = Path.Combine(output, "after-paste.qyread");
            using (var release = new ManualResetEventSlim())
            {
                tools.StartImport(new MarginImageCodec.Batch(1, () =>
                {
                    if (!release.Wait(5000)) throw new TimeoutException();
                    return [original with { Id = Guid.NewGuid(), Caption = "先粘贴" }];
                }));
                tools.StartImport(new MarginImageCodec.Batch(1, () =>
                    [original with { Id = Guid.NewGuid(), Caption = "后粘贴" }]));
                var immediate = w.SaveToAsync(syncPath);
                check(!immediate.IsCompleted && !File.Exists(syncPath), "立即保存等待两张图全部就绪");
                m.Comment.AppendText(" 正在输入。");
                release.Set();
                Finish(immediate);
                var read = ReadingFile.LoadAsync(syncPath, default);
                Finish(read);
                var note = read.Result.Notes.Single();
                check(note.Comment.EndsWith("正在输入。", StringComparison.Ordinal) &&
                    note.Markup!.Pictures.Select(p => p.Caption).SequenceEqual([Caption, "先粘贴", "后粘贴"]),
                    "按粘贴先后存储，解码途中输入不丢失");
            }
            var inProgress = w.SaveToAsync(syncPath);
            m.Comment.AppendText(" 另外一笔。");
            Finish(inProgress);
            check(w.IsModified && m.Comment.Text.EndsWith("另外一笔。", StringComparison.Ordinal), "存盘时的修改仍标为待保存");
            Finish(w.SaveToAsync(syncPath));
            check(!w.IsModified, "完成追存后清除待保存标记");
            var missing = Path.Combine(output, "missing.png");
            var pngPath = Path.Combine(output, "selection.png");
            File.WriteAllBytes(pngPath, bytes);
            tools.StartImport(MarginImageCodec.Files([pngPath, missing]));
            Finish(tools.Import);
            check(tools.Hint.IsVisible && tools.Value.Pictures.Count == 3, "多图中有一张失败时不部分写入");
            tools.StartImport(MarginImageCodec.Files([pngPath, pngPath]));
            Finish(tools.Import);
            check(tools.Value.Pictures.Count == 5, "批量插入两张，分别拥有独立标识");
            tools.StartImport(MarginImageCodec.Files(Enumerable.Repeat(pngPath, 4).ToArray()));
            check(tools.Hint.IsVisible && tools.Value.Pictures.Count == 5 && tools.Import.IsCompleted, "超出单条图片上限前拒绝");
            Pick(caption);
            Click(m.Translate);
            Wait(() => !w.Busy && fake.Sources.Count > 0, "模拟翻译");
            check(fake.Sources.All(s => !s.Contains("模型 B 找到了") && !s.Contains("同样的准确率下") &&
                !s.Contains("iVBOR") && !s.Contains("这两个模型")), "翻译请求不携带图片、笔记或图注");
            var calls = fake.Sources.Count;
            SelectWords();
            check(!w.TryPasteSelection(true, data), "图片文本混合时不会覆盖校对文字");
            check(w.TryPasteSelection(false, data), "单行选文直接粘图");
            Finish(w.SelectionPaste);
            check(w.Snapshot().Annotations.Count == 1 && tools.Value.Pictures.Count == 2 &&
                tools.Value.Symbol == MarginSymbol.Question && m.Comment.Text == annotated.Comment, "重复选文追加图片，保留原批注和记号");
            var lineTwo = m.TextLayer.Rows[m.TextLayer.Rows.ToList().FindIndex(l => l.Bounds == row.Bounds) + 1];
            var lastGlyph = lineTwo.Glyphs[^1].Bounds;
            void SelectLines()
            {
                var end = new Point((lastGlyph.X + .8 * lastGlyph.Width) * (m.Paper.Width - 2) / book.Layout.Pages[0].Width,
                    lastGlyph.CenterY * (m.Paper.Height - 2) / book.Layout.Pages[0].Height);
                m.BeginGesture(Position(at, .1), false, false);
                m.ExtendGesture(end);
                m.EndGesture(end);
                Settle();
            }
            SelectLines();
            check(m.RegionText.IsVisible && m.PendingMarks.IsVisible && m.PendingPaste.IsVisible, "长选文可直接粘图和高亮");
            check(w.TryPasteSelection(false, broken), "拦截损坏的剪贴板图像");
            Finish(w.SelectionPaste);
            check(w.Snapshot().Annotations.Count == 1 && m.RegionText.IsVisible, "插图失败保留选文但不创建空记录");
            check(w.TryPasteSelection(false, data), "多行选文直接插图");
            Finish(w.SelectionPaste);
            check(w.Snapshot().Annotations.Count == 2 && m.Selected?.TextLines?.Count == 2 &&
                tools.Value.Pictures.Count == 1, "录入图片后保留逐行坐标");
            SelectLines();
            Click(m.PendingMarks.Children.OfType<Button>().Single(b => Equals(b.Tag, MarginColor.Blue)));
            Wait(() => !w.Busy && tools.Value.Color == MarginColor.Blue, "原选区改色");
            check(w.Snapshot().Annotations.Count == 2 && tools.Value.Pictures.Count == 1, "同一多行选区改色不丢图或重复记录");
            Click(m.Underline);
            check(tools.Value.UnderlineOnly, "只画线支持多行");
            Click(m.Underline);
            check(!tools.Value.UnderlineOnly && tools.Value.Pictures.Count == 1, "恢复多行高亮");
            m.SelectAt(new(figure.Rect.CenterX, figure.Rect.CenterY));
            Wait(() => !w.Busy && m.Selected?.DraftImage != null, "打开截图笔记草稿");
            check(Paste(false, data) && w.Snapshot().Annotations.Count == 3 && tools.Value.Pictures.Count == 1,
                "只粘图也能同时保留原页截图");
            check(fake.Sources.Count == calls, "向单行、多行和截图粘贴均不发送模型请求");
            Finish(w.ShowMarginExampleAsync());
            check(w.Snapshot().IsExample && m.Selected?.Markup?.Pictures.Single().Strokes?.Length > 0,
                "教学示例具有可编辑笔迹 " + w.Status.Text);
            Wait(() => m.IsVisible && m.Original.Source != null, "教学原图");
            check(w.Snapshot().Notes.Count == 2 && fake.Sources.Count == calls && !w.IsModified, "预置教学材料不调用服务且不产生待保存内容");
            m.Viewport.ScrollToHome();
            Capture("studio-example");
            var demo = w.Snapshot();
            Finish(w.ExportToAsync(Path.Combine(output, "example.margins.pdf"), "MarginPdf"));
            var feishu = Path.Combine(output, "example.docx");
            Finish(NotebookExport.WriteFeishuAsync(feishu, demo, default,
                p => NotebookFormula.Render(p, w.Dispatcher, default)));
            check(File.Exists(feishu) && File.Exists(Path.Combine(output, "example.margins.pdf")),
                "教学材料可直接导出");
            var demoFormula = demo.Layout.Blocks.Single(b => b.Translation?.Contains("mathrm{TP}") == true);
            Pick(demoFormula);
            Click(m.FormulaSource);
            var savedPictures = tools.Value.Pictures.Count;
            var observed = false;
            var action = w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                if (Application.Current.Windows.OfType<MarginSketchWindow>().FirstOrDefault(s => s.IsVisible) is not { } sketch)
                    return;
                observed = true;
                sketch.Box.IsChecked = true;
                sketch.Paper.Strokes.Add(sketch.MakeShape(new(80, 32), new(370, 78)));
                sketch.Caption.Text = "核对原页定义";
                sketch.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            Click(w.PictureDetail.AnnotateCopy);
            check(observed && action.Status == DispatcherOperationStatus.Completed &&
                tools.Value.Pictures.Count == savedPictures + 1 && tools.Value.Pictures.Last().Strokes?.Length > 0,
                "核对原式后使用实际模态画布写入圈画副本");
            check(fake.Sources.Count == calls, "核对与圈画原式不发送论文内容");
        }
        finally
        {
            w.CloseForExit();
            pump();
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }

    private static MarginPicture ExerciseSketch(MarginPicture original, Action<bool, string> check, Action pump)
    {
        MarginSketchWindow WindowFor(MarginPicture? picture)
        {
            var window = new MarginSketchWindow(picture)
            {
                ShowActivated = false,
                Top = -18000,
                Left = -18000,
                WindowStartupLocation = WindowStartupLocation.Manual
            };
            window.Show();
            pump();
            return window;
        }
        var win = WindowFor(original);
        win.Pen.IsChecked = true;
        var red = win.Paper.DefaultDrawingAttributes.Color;
        win.Marker.IsChecked = true;
        var amber = win.Paper.DefaultDrawingAttributes.Color;
        check(red != amber && win.Paper.DefaultDrawingAttributes.IsHighlighter, "自由画笔和荧光笔可独立配色");
        win.Erase.IsChecked = true;
        check(win.Paper.EditingMode == InkCanvasEditingMode.EraseByStroke, "橡皮模式保持生效");
        win.Ellipse.IsChecked = true;
        check(win.Paper.DefaultDrawingAttributes.Color == red && win.Paper.EditingMode == InkCanvasEditingMode.None,
            "切回形状时沿用普通笔色，不沾染荧光笔");
        var snap = MarginSketchWindow.Snap(new Point(20, 30), new Point(110, 57), "Box", 180, 100);
        check(snap == new Point(90, 100), "约束正方形且不越过纸面");
        snap = MarginSketchWindow.Snap(new Point(120, 120), new Point(70, 40), "Ellipse", 160, 130);
        check(snap == new Point(40, 40), "反向拖动可画正圆");
        snap = MarginSketchWindow.Snap(new Point(10, 40), new Point(96, 44), "Arrow", 180, 100);
        check(Math.Abs(snap.Y - 40) < .0001 && snap.X > 90, "按住 Shift 可画水平箭头");
        var cursor = new Point(win.CanvasView.ActualWidth * .52, win.CanvasView.ActualHeight * .43);
        var paperPoint = win.CanvasView.TranslatePoint(cursor, win.Surface);
        win.ZoomAt(2.25, cursor);
        pump();
        win.UpdateLayout();
        var offset = win.Surface.TranslatePoint(paperPoint, win.CanvasView) - cursor;
        check(offset.Length < 2.5 && win.CanvasView.ScrollableWidth > 0, "画布放大保持光标位置 " + offset);
        win.ZoomAt(1);
        pump();
        win.UpdateLayout();
        check(win.CanvasView.ScrollableWidth < 1 && win.CanvasView.ScrollableHeight < 1, "整图复位不裁剪边缘");
        var h = win.Surface.Height;
        var w = win.Surface.Width;
        win.Weight.Value = 5;
        win.Paper.Strokes.Add(win.MakeShape(new(w * .745, h * .695), new(w * .86, h * .84)));
        win.Arrow.IsChecked = true;
        win.Paper.Strokes.Add(win.MakeShape(new(w * .62, h * .56), new(w * .745, h * .72)));
        win.Caption.Text = Caption;
        pump();
        ReadingWorkspaceChecks.Capture(win, "studio-sketch");
        var picture = win.Snapshot();
        check(picture.Strokes?.Length > 0 && picture.Original!.SequenceEqual(original.Preview) &&
            !picture.Preview.SequenceEqual(picture.Original!), "笔迹层和底图分开保存");
        win.Caption.Clear();
        win.Paper.Strokes.Clear();
        win.Close();
        var editing = WindowFor(picture);
        editing.ZoomAt(2.8);
        pump();
        check(editing.Snapshot().Preview.SequenceEqual(picture.Preview) &&
            editing.Snapshot().Strokes!.SequenceEqual(picture.Strokes!), "缩放不会写回画布或改变笔迹");
        check(editing.Paper.Strokes.Count == 2 && editing.Caption.Text == Caption, "重开画布后笔迹可编辑");
        editing.Clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        check(editing.Snapshot().Preview.SequenceEqual(original.Preview), "清空笔迹可无损还原底图");
        editing.Undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        check(editing.Paper.Strokes.Count == 2 && editing.Redo.IsEnabled, "可撤销清空");
        editing.Redo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        check(editing.Paper.Strokes.Count == 0, "可重做");
        editing.Undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editing.Close();
        var blank = WindowFor(null);
        blank.Marker.IsChecked = true;
        check(blank.Paper.DefaultDrawingAttributes.IsHighlighter, "荧光笔模式");
        blank.Paper.Strokes.Add(new Stroke(new System.Windows.Input.StylusPointCollection(new Point[] { new(25, 60), new(215, 90) }),
            blank.Paper.DefaultDrawingAttributes.Clone()));
        check(blank.Snapshot() is { Strokes.Length: > 0, Original: null }, "空白纸独立手写");
        blank.Paper.Strokes.Clear();
        blank.Close();
        return picture;
    }

    private static void Export(string output, ReadingWindow w, ReadingSnapshot saved, Action<Task> finish,
        Action<bool, string> check)
    {
        byte[]? Typeset(MathTextPart part) => NotebookFormula.Render(part, w.Dispatcher, default);
        var file = Path.Combine(output, "notes");
        finish(NotebookExport.WriteAsync(file + ".md", saved, default));
        var md = File.ReadAllText(file + ".md");
        check(md.Contains(Caption) && md.Contains("重点") && Directory.GetFiles(file + ".assets").Length == 3,
            "Markdown 保留三张图片及标记、图注");
        finish(NotebookExport.WriteAsync(file + ".docx", saved, default, Typeset));
        finish(NotebookExport.WriteFeishuAsync(file + ".feishu.docx", saved, default, Typeset));
        finish(NotebookExport.WriteAsync(file + ".pdf", saved, default, Typeset));
        finish(w.ExportToAsync(file + ".margins.pdf", "MarginPdf"));
        foreach (var name in new[] { ".docx", ".feishu.docx" })
        {
            using var zip = ZipFile.OpenRead(file + name);
            var doc = XDocument.Load(zip.GetEntry("word/document.xml")!.Open());
            var text = string.Concat(doc.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value));
            check(text.Contains(Caption) && text.Contains("疑问") && !text.Contains(@"\frac") &&
                zip.Entries.Count(e => e.FullName.StartsWith("word/media/", StringComparison.Ordinal)) >= 5,
                "Word 内嵌圈画和公式 " + name);
        }
        foreach (var name in new[] { ".pdf", ".margins.pdf" })
        {
            check(File.Exists(file + name), $"PDF 已生成 {name} {w.Status.Text}");
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(file + name);
            var text = string.Concat(pdf.GetPages().Select(p => p.Text));
            check(text.Contains("召回率") && text.Contains("模型") && !text.Contains(@"\frac") &&
                pdf.GetPages().Sum(p => p.NumberOfImages) >= 5, "PDF 内嵌图片、公式并保留可搜索的文字 " + name);
        }
        var research = new ResearchNotebook("读图笔记", NotebookMaterial.Collect(saved, Guid.NewGuid()));
        check(research.Items.Sum(i => i.Markup?.Pictures.Count ?? 0) == 2 &&
            NotebookExport.ResearchContents(research).Count(p => p.Png != null) == 3, "收录到研究笔记保留配图");
    }
}
