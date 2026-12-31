using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using LightTranslate.App;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;
using LightTranslate.Core.Geometry;
using static ReadingWorkspaceChecks;

internal static class ResearchWorkspaceChecks
{
    public static void Run(ReadingServices services, string folder, Action<bool, string> check, Action pump,
        Action<Button> click, Action<Task> finish, Action<Func<bool>, string> until, Action<bool> theme)
    {
        static void Display(Window window)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -18000;
            window.Top = -18000;
            window.ShowInTaskbar = window.ShowActivated = false;
            window.Show();
        }
        var store = new StudyLibrary(Path.Combine(folder, "isolated-library", Guid.NewGuid().ToString("N")));
        services = services with { Library = store };
        var window = new ReadingWindow(services) { Width = 1330, Height = 848 };
        void Settle() { pump(); window.UpdateLayout(); pump(); }
        Display(window);
        var source = Path.Combine(folder, "Recall-example.pdf");
        var entryFile = Path.Combine(folder, "annotations.qyread");
        try
        {
            Settle();
            check(window.Home.LibraryTools.IsVisible, "正常启动可以访问文献库");
            Capture(window, "desk-first");
            var oldWidth = window.Width;
            var oldHeight = window.Height;
            window.Width = 880;
            window.Height = 570;
            Settle();
            Capture(window, "desk-min");
            window.Width = oldWidth;
            window.Height = oldHeight;
            Settle();
            finish(window.OpenAsync(entryFile));
            check(window.PageNotes.Annotations.Count == 4, "导入已有四张图片的存档");
            click(window.PageNotesButton);
            window.PageNotes.Open(window.PageNotes.Annotations[1]);
            window.PageNotes.Comment.Text = "核查两个分类器的 TP 与 FN，记录类别不平衡。";
            Settle();
            until(() => window.CurrentItem is not null, "图文笔记自动保存");
            check(store.List().Count == 1 && store.List()[0].Notes == 4, "加密图文文献入库");
            var entry = store.List()[0];
            var paper = store.Load(entry.Id).Paper!;
            check(paper.Annotations[1].Comment.Contains("类别不平衡"), "自动保存内容与编辑内容相同");
            var images = NotebookMaterial.Collect(paper, entry.Id);
            var originalTable = paper.Annotations[1];
            var linkedRows = paper.Layout.Blocks.Select(b =>
                b.Text == originalTable.Quote ? b with { Translation = "表 1　在同一组 100 个样本上比较两种分类器。" } :
                b.Text.Contains("denominator") ? b with { Text = "Table 1 shows 8 true positives and 2 false negatives for model B.",
                    Translation = "表 1 显示模型 B 有 8 个真正例和 2 个假负例。" } : b).ToArray();
            var related = AnnotationEvidence.Find(originalTable, linkedRows, new PaperLinks(linkedRows));
            window.PageNotes.ShowEvidence(related, _ => { });
            check(window.PageNotes.Citations.Children.Count == 1 && window.PageNotes.CaptionTranslation.Text.Contains("100"),
                "图表题注与明确的正文引用、数值共同显示");
            window.PageNotes.EvidenceExpander.IsExpanded = true;
            Settle();
            Capture(window, "evidence");
            window.PageNotes.ShowEvidence(new("", "", []), _ => { });
            check(images.Length == 4 && images.All(i => i.Paper == entry.Id && i.Image is not null),
                "组装保留原页图与文献标识");
            Capture(window, "source-advanced");
            click(window.PageNotes.Done);
            click(window.OriginalView);
            Settle();
            check(window.PagePreview.IsVisible && !window.ReadingPane.IsVisible && window.PagePreview.ExitOriginal.IsVisible,
                "整页模式下原件独占工作区");
            Capture(window, "source-full");
            click(window.PagePreview.ExitOriginal);
            check(window.ReadingPane.IsVisible && !window.PagePreview.IsVisible, "从原页整屏返回");
            var chartRow = window.Paragraphs.Items.OfType<ReadingParagraph>().First(r =>
                r.Block.Kind == LightTranslate.Core.Documents.DocumentBlockKind.Figure);
            finish(window.CaptureBlockAsync(chartRow));
            check(window.PageNotes.Active?.Kind == AnnotationKind.Figure && window.PageNotes.Annotations.Count == 4,
                "正文图片直达原图笔记且不重复新建");
            click(window.PageNotes.Done);
            window.Ruler.Value = 3;
            Settle();
            finish(window.CommitAsync(true));
            finish(window.OpenAsync(source));
            check(window.PageNotes.Annotations.Count == 4 && window.Current?.Anchor.Index == 3, "重复打开原件恢复笔记和位置");
            var samples = new[] { "Evaluating Recall in Imbalanced Data", "Limitations of Accuracy as a Metric", "Uncertainty in Classification" };
            foreach (var name in samples)
            {
                var path = Path.Combine(folder, name + ".md");
                File.WriteAllText(path, "# " + name + "\n\n## Methods\n\nA model can miss all positive cases and still classify 90% of the samples correctly.\n\n## Results\n\nWe measure recall with a held-out dataset.");
                finish(window.OpenAsync(path));
                window.Ruler.Value = 2;
                finish(window.CommitAsync(true));
                Settle();
            }
            check(store.List().Count == 4, "连续打开多份文稿独立入库");
            store.Update(entry.Id, item => item with { Starred = true, Topic = "分类指标" });
            click(window.Brand);
            until(() => window.Home.Recent.Children.Count >= 2, "首页最近文献");
            Capture(window, "desk-recent");
            var manual = new ReadingGuideWindow(1);
            Display(manual);
            Settle();
            check(manual.Rows.Children.Count == 13, "笔记帮助保留原有九项并增加粘图、圈画、索引和存档说明");
            Capture(manual,"handbook");
            foreach (var topic in new[] { "把截图放进页边笔记", "在图片上做标记", "按颜色找回原文", "保存带笔迹的图文笔记", "确认分子、分母与上下标" })
            {
                manual.Filter.Text = topic;
                check(manual.Rows.Children.Count == 1 && manual.Rows.Children[0] is Border, "可从手册找到" + topic);
            }
            manual.Filter.Text = "对着图读懂方法";
            check(manual.Rows.Children.Count == 1 && manual.Rows.Children[0] is Border, "可从笔记帮助搜索方法导读");
            manual.Filter.Text = "图文手写";
            check(manual.Rows.Children.Count == 1 && manual.Rows.Children[0] is Border, "可检索独立手写页说明");
            manual.Filter.Text = "Ctrl+Shift+J";
            check(manual.Rows.Children.Count == 1 && manual.Rows.Children[0] is Border, "跨章节查询连续取材快捷键");
            manual.Close();
            var sameTitle = store.List().First(x => !x.IsNotebook);
            window.Home.ContinueReading(sameTitle.Title, false, Guid.NewGuid());
            window.Home.UpdateRecent([sameTitle], false);
            check(window.Home.ContinueButton.IsVisible, "同名的不同文献各有入口");
            window.Home.ContinueReading(sameTitle.Title, false, sameTitle.Id);
            check(!window.Home.ContinueButton.IsVisible, "当前文献就是上次阅读时只显示一次");
            window.Home.UpdateRecent(store.List(), false);
            finish(window.ShowShelfAsync(false));
            check(window.Home.Shelf.Results.Items.Count == 4 && window.Home.Shelf.IsVisible, "库列表显示文献");
            Capture(window, "library");
            var shelf=window.Home.Shelf;
            check(shelf.Results.Items.Groups?.Count==2 && shelf.Topics.Items.Count==3 &&
                window.Home.TopicLinks.Children.Count==2,"分类与未分类分别显示，书桌有对应入口");
            var toMove=store.List().Where(item=>item.Topic=="").Take(2).ToArray();
            foreach (var hit in shelf.Results.Items.OfType<LibraryMatch>().Where(x=>toMove.Any(i=>i.Id==x.Item.Id)))
                shelf.Results.SelectedItems.Add(hit);
            Settle();
            check(shelf.Filing.IsVisible && shelf.Results.SelectedItems.Count==2,"支持多选整理");
            finish(shelf.FileItemsAsync(toMove.Select(x=>x.Id).ToArray(),"模型评估"));
            until(()=>window.Home.TopicLinks.Children.Count==3,"书桌分类同步");
            check(store.List().Count(x=>x.Topic=="模型评估")==2 &&
                store.List().Where(x=>x.Topic=="模型评估").All(x=>toMove.Any(i=>i.Id==x.Id && i.Stamp==x.Stamp)),
                "归类不创建新的文献版本");
            Capture(window,"library-groups");
            window.Home.SetPage("Home");Settle();
            Capture(window,"desk-topics");
            var groupLink=window.Home.TopicLinks.Children.OfType<Button>().Single(b=>b.ToolTip.ToString()!.StartsWith("模型评估"));
            click(groupLink);
            until(()=>shelf.IsVisible && shelf.CurrentTopic=="模型评估" && shelf.Results.Items.Count==2,"书桌直达分类");
            shelf.Query.Text="held-out";
            finish(shelf.FilterAsync(false));
            check(shelf.Results.Items.Count==2,"全文检索保留分类");
            finish(window.ShowShelfAsync(false));
            window.Home.Shelf.Query.Text = "类别不平衡";
            finish(window.Home.Shelf.FilterAsync(false));
            check(window.Home.Shelf.Results.Items.Count == 1, "从全库检索图表评论");
            var match = (LibraryMatch)window.Home.Shelf.Results.Items[0];
            check(match.Image == paper.Annotations[1].Id, "检索命中的图片 ID");
            window.Home.Shelf.Inspect(store.List().First(p => p.Id == entry.Id));
            Settle();
            Capture(window, "library-match");
            finish(window.OpenLibraryAsync(match));
            Settle();
            check(window.PageNotes.Active?.Id == match.Image && window.PageNotes.Editor.IsVisible, "跨库检索回到对应批注");
            window.PageNotes.Comment.Text += " 另核对假阳性数。";
            finish(window.OpenLibraryAsync(new LibraryMatch(store.List().First(p => p.Id != entry.Id), "")));
            check(store.Load(entry.Id).Paper!.Annotations[1].Comment.Contains("另核对假阳性数。"), "尚未到定时保存的内容在切换文稿前落盘");
            var restored = store.List().Single(doc => doc.Id == entry.Id);
            finish(window.OpenLibraryAsync(new(restored, ""), restored.Versions.Last()));
            check(window.CurrentItem is { } restoredItem && restoredItem.Id != entry.Id && restoredItem.Title.Contains("副本"), "恢复指定历史版本为独立副本");
            check(store.Load(entry.Id).Paper!.Annotations[1].Comment.Contains("另核对假阳性数。"), "恢复版本不覆盖当前记录");
            var sample = store.List().First(i => i.Title == samples[0]);
            var doc = store.Load(sample.Id).Paper!;
            var passage = NotebookMaterial.FromText(doc, sample.Id, doc.Layout.Blocks[2], 2);
            var dialog = new CollectDialog([new MaterialGroup("图表、公式与文字", images)], [sample with { Title = "组会笔记", IsNotebook = true }]);
            Display(dialog);
            Settle();
            check(dialog.Items.Length == 4 && dialog.Target?.Title == "组会笔记", "可以将本篇原图同时收入指定的研究笔记");
            Capture(dialog, "choose-pad");
            dialog.Close();
            var table = PaperRecord.TableFor([
                new("模型 A", "始终预测负例", "100 个模拟样本", "准确率 90%，召回率 0%", "漏掉全部正例", "假阴性"),
                new("模型 B", "识别部分正例", "相同样本", "准确率 90%，召回率 80%", "8 个假阳性", "误报成本")
            ]);
            var pad = new NotebookWindow(store, ResearchNotebook.New("分类器评估　研读笔记")) { Width = 1280, Height = 800 };
            Display(pad);
            pad.Insert([new NoteItem { Kind = NoteElement.Section, Title = "如何理解相同的准确率" }, images[0], images[1], images[2], passage, table]);
            Settle();
            check(pad.Book.Items.Count == 6 && pad.Cells.Children.Count == 18, "多图、跨论文选段与可编辑对比表");
            pad.Move(4,1);
            check(pad.Book.Items[1].Paper == sample.Id && pad.Book.Items[2].Image is not null, "自由调整笔记顺序并保留来源");
            pad.GoTo(pad.Book.Items[2].Id);
            pad.Body.Text = "两组的准确率都为 90%。需要同时报告召回率。";
            until(() => pad.Papers.Items.Count >= 4, "笔记可从文献库取材");
            pad.Papers.SelectedItem = pad.Papers.Items.Cast<LibraryItem>().First(i => i.Id == entry.Id);
            pad.SavedMaterial.IsChecked = true;
            pad.SavedMaterial.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            until(() => pad.Material.Items.Count == 4, "素材栏显示四条图文笔记");
            Capture(pad, "pad-editor");
            var inspectedNote = pad.Current;
            PictureViewerChecks.Inspect(pad, pad.ImagePaper, pad.PictureDetail, Settle, check, "research-note-detail");
            check(pad.Current == inspectedNote && pad.Body.Text.Contains("召回率"), "研究笔记返回原图文，编辑内容不变");
            check(pad.EditPane.IsVisible && pad.MainScroll.Items.Count == 6, "连续笔记保留全部条目与当前编辑器");
            check(pad.Book.Items[2].OriginBounds.HasValue && pad.Book.Items[2].OriginPage == 1, "保留原页矩形位置用于重复检查");
            click(pad.InsertReference);
            until(() => pad.PickList.Items.Count >= 4 && !pad.PickerCount.Text.Contains("正在读取"), "引用面板列出已选论文素材");
            check(!pad.IncludeCopies.IsChecked.GetValueOrDefault() && pad.PickList.Items.Count == 4, "默认剔除同源恢复副本");
            Capture(pad, "pad-reference");
            pad.IncludeCopies.IsChecked = true;
            pad.IncludeCopies.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            until(() => pad.PickList.Items.Count > 4 && !pad.PickerCount.Text.Contains("正在读取"), "可主动展开恢复副本");
            pad.IncludeCopies.IsChecked = false;
            pad.IncludeCopies.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            until(() => pad.PickList.Items.Count == 4 && !pad.PickerCount.Text.Contains("正在读取"), "切回正式原件");
            pad.PickerQuery.Text = "表格";
            check(pad.PickList.Items.Count > 0 && pad.PickInsert.IsEnabled, "按表格限定原页素材");
            click(pad.PickInsert);
            check(pad.DuplicateBar.IsVisible && pad.Book.Items.Count == 6, "已有表格仅提示，不改写原笔记");
            Capture(pad, "pad-duplicate");
            click(pad.ReuseMaterial);
            check(pad.Current?.CropId == images[1].CropId, "按已有位置跳到表格");
            check(!pad.OfferMaterials([images[1]]) && pad.KeepBoth.IsVisible, "重复插图仍可作为新用途插入");
            click(pad.KeepBoth);
            check(pad.Book.Items.Count == 7 && pad.Current?.Id != pad.Book.Items[3].Id, "保留独立的同源副本");
            click(pad.Remove);
            click(pad.FindBlock);
            pad.PickerQuery.Text = "批注 需要同时报告";
            check(pad.PickList.Items.Count == 1 && pad.Book.Items.Count == 6, "在长笔记中组合查找批注，不改正文结构");
            click(pad.PickInsert);
            check(pad.Current?.Id == pad.Book.Items[2].Id && pad.Body.Text.Contains("需要同时报告"), "检索直接回到目标编辑区");
            click(pad.ExportSettings);
            check(pad.ExportRange.IsVisible && pad.ExportType.IsVisible, "按需展开范围与格式");
            pad.ExportRange.SelectedIndex = 1;
            pad.ExportType.SelectedIndex = 2;
            check(pad.ExportLabel.Text == "本节 · PDF", "收起时主按钮明确所选范围和格式");
            pad.ExportRange.SelectedIndex = pad.ExportType.SelectedIndex = 0;
            click(pad.ExportSettings);
            check(pad.Papers.Text == "Accuracy and Recall" || pad.Papers.SelectedItem.ToString() == "Accuracy and Recall", "选择器只显示论文名称");
            pad.GoTo(pad.Book.Items[3].Id);
            click(pad.GroupButton);
            check(pad.Current!.Panels.Count == 2 && pad.Book.Items.Count == 5, "合并图表保留各自来源");
            pad.Body.Text = "两种表示应当指向同一组样本。";
            Capture(pad, "pad-group");
            click(pad.GroupButton);
            check(pad.Book.Items.Count == 7 && pad.Current?.Body.Contains("同一组样本") == true, "拆分图组保留总评和每张图");
            pad.GoTo(pad.Book.Items[3].Id);
            pad.GoTo(pad.Book.Items.Last().Id);
            ((TextBox)pad.Cells.Children[1]).Text = "分类器 A";
            Settle();
            check(pad.Book.Items.Last().Table.Contains("分类器 A"), "编辑表头写入笔记");
            Capture(pad, "pad-table");
            pad.Insert([new NoteItem { Kind = NoteElement.Formula, Title = "计算召回率", Body = @"R = \frac{TP}{TP+FN}" }]);
            Settle();
            check(pad.Formula.IsVisible && pad.Rendered.RenderedFormulaCount == 1, "独立公式实时排版");
            var padPhoto = new DataObject();
            padPhoto.SetData("PNG", new MemoryStream(images[0].Image!, false));
            check(pad.NoteTools.TryPaste(true, padPhoto), "研究笔记正文可粘贴配图");
            finish(pad.NoteTools.Import);
            var photoId = pad.Current!.Markup?.Pictures.Single().Id;
            check(photoId != null && pad.NoteTools.Photo.Source != null, "研究笔记显示附加配图");
            var savedBody = pad.Body.Text;
            pad.Body.Text = @"\(x_{i} + \frac{1}{2}\)";
            until(() => pad.Rendered.Text == pad.Body.Text && pad.Rendered.RenderedFormulaCount == 1, "公式条目保留已有分隔符");
            pad.Body.Text = savedBody;
            finish(pad.SaveAsync(true));
            check(store.Load(pad.Entry!.Id).Notebook!.Items.Last().Markup?.Pictures.Single().Id == photoId,
                "研究笔记加密保存后可恢复配图");
            click(pad.NoteTools.Remove);
            click(pad.Remove);
            click(pad.Undo);
            check(pad.Current?.Kind == NoteElement.Formula, "撤销移除恢复原位置");
            click(pad.PreviewButton);
            check(pad.Preview.Items.Count > pad.Book.Items.Count, "预览包含题注和出处");
            Capture(pad, "pad-preview");
            click(pad.PreviewButton);
            finish(pad.SaveAsync(true));
            var padId = pad.Entry!.Id;
            var stored = store.Load(padId).Notebook!;
            check(stored.Items.Count(i => i.Image != null) == 3 && stored.Items[1].Source == sample.Title, "重载保留图及跨篇出处");
            var researchRoot = Path.Combine(folder, "研究笔记组合样例");
            foreach (var type in new[] { ".docx", ".pdf", ".md", ".feishu.docx" })
            {
                var file = researchRoot + type;
                var online = type.StartsWith(".feishu");
                finish(NotebookExport.WriteResearchAsync(file, stored, online, default, p => NotebookFormula.Render(p, window.Dispatcher, default)));
                check(File.Exists(file) && new FileInfo(file).Length > 600, "研究笔记导出 " + type);
                if (type.EndsWith(".docx"))
                {
                    using var zip = ZipFile.OpenRead(file);
                    var body = XDocument.Load(zip.GetEntry("word/document.xml")!.Open());
                    check(body.Descendants().Count(x => x.Name.LocalName == "tc") == 18 &&
                        body.Descendants().Count(x => x.Name.LocalName == "inline") == 4, "导出带有原生表格和独立内嵌图");
                    check(!body.ToString().Contains(folder) && body.ToString().Contains("分类器 A"), "导出无本机路径且表格可编辑");
                }
            }

            pad.ExportRange.SelectedIndex = 2;
            Settle();
            check(pad.SelectedBook.Items.Count == 1, "仅导出当前内容块");
            pad.ExportRange.SelectedIndex = 1;
            check(pad.SelectedBook.Items.First().Kind == NoteElement.Section, "按一级标题确定本节");
            pad.ExportRange.SelectedIndex = 0;
            finish(pad.ExportBookAsync(researchRoot + ".feishu.docx", pad.Book, true));
            pad.ExportRange.SelectedIndex = 3;
            check(!pad.SelectedBook.Items.Any(), "飞书版成功导出后无新增改动");
            pad.Body.Text = @"R = \frac{TP}{TP+FN} = 0.8";
            check(pad.SelectedBook.Items.Count == 1 && pad.SelectedBook.Items[0].Kind == NoteElement.Formula,
                "仅显示上次导出后改动的公式");
            pad.ExportRange.SelectedIndex = 0;
            click(pad.FocusMode);
            check(!pad.OutlinePane.IsVisible && !pad.SourcePane.IsVisible, "进入独立笔记专注书写");
            click(pad.FocusMode);
            pad.Width = 868;
            pad.Height = 580;
            theme(true);
            Settle();
            Capture(pad, "pad-compact");
            pad.Body.Text = @"R_B = \frac{8}{8+2}";
            pad.Close();
            check(store.Load(padId).Notebook!.Items[^1].Body.Contains("8+2"), "关闭笔记窗口立即保存最后输入");
            theme(false);
            var items = store.List().Where(x => x.Id == entry.Id || x.Id == sample.Id).ToArray();
            var matrix = new PaperMatrix(store, items, images[0]) { Width = 1210, Height = 760 };
            Display(matrix);
            Settle();
            check(matrix.Sheet.Children.OfType<DockPanel>().Count() == 10, "按五个维度并排比较文献");
            foreach (var panel in matrix.Sheet.Children.OfType<DockPanel>())
            {
                var cell = panel.Children.OfType<TextBox>().Single();
                if (Grid.GetColumn(panel) == 2) cell.Text = new[] { "以始终预测负例为例", "类别不平衡的教学示例", "可能漏掉所有正例，准确率仍达 90%。", "准确率无法反映漏检情况", "结合召回率和特异度核对" }[Grid.GetRow(panel)-1];
                if (Grid.GetColumn(panel) == 1) cell.Text = new[] { "用 TP 和 FN 计算召回率", "100 个模拟样本，含 10 个正例", "准确率相同，召回率不同", "正负例不均衡", "核查误报成本" }[Grid.GetRow(panel)-1];
            }
            Settle();
            var firstCell = matrix.Sheet.Children.OfType<DockPanel>().First(panel => Grid.GetColumn(panel) == 1 && Grid.GetRow(panel) == 1);
            var oldMethod = firstCell.Children.OfType<TextBox>().Single().Text;
            check(matrix.Bind(entry.Id,0,images[0],true), "将选段追加到非空单元格");
            string MethodValue() => matrix.Sheet.Children.OfType<DockPanel>().First(p => Grid.GetColumn(p) == 1 && Grid.GetRow(p) == 1)
                .Children.OfType<TextBox>().Single().Text;
            check(MethodValue().StartsWith(oldMethod) && MethodValue().Length > oldMethod.Length, "原结论保持不变");
            click(matrix.UndoBinding);
            check(MethodValue() == oldMethod, "一步撤销填入和绑定");
            matrix.ShowEvidence(entry.Id, 2);
            until(() => matrix.EvidenceList.Items.Count > 0, "从单元格查找当前论文材料");
            matrix.EvidenceSearch.Text = "表格";
            until(() => matrix.Proof.Children.OfType<NotebookPreview>().Any(p => p.Part?.Png != null), "原图可在绑定前核对");
            Capture(matrix, "matrix-source");
            click(matrix.LinkEvidence);
            check(!matrix.EvidencePane.IsVisible, "关联原图后一键回到矩阵");
            check(matrix.Bind(entry.Id, 2, images[0], false), "同一结论可关联多份证据");
            check(!matrix.Bind(entry.Id, 2, images[0], false) && !matrix.Bind(entry.Id, 2, passage, false),
                "避免同格重复和错误论文来源");
            check(matrix.Bind(entry.Id, 0, images[2], false) && matrix.Bind(sample.Id, 2, passage, false),
                "对比表支持公式和另一篇论文原句");
            var conclusion = matrix.Sheet.Children.OfType<DockPanel>().Single(x => Grid.GetColumn(x) == 1 && Grid.GetRow(x) == 3)
                .Children.OfType<TextBox>().Single();
            conclusion.Text = "准确率均为 90%，召回率分别为 0% 和 80%。";
            Settle();
            Capture(matrix, "matrix");
            click(matrix.Send);
            check(matrix.Output.Length == 1 && matrix.Output[0].Table.Contains("误报成本") &&
                matrix.Output[0].Citations.Count == 4, "改写矩阵后快照仍保留，已关联的原图不重复插入");
            var comparison = new ResearchNotebook("两类分类器的对比记录", matrix.Output);
            var compact = store.List().First(x => x.Id == entry.Id).Review!;
            check(compact.Evidence.Count == 3 && compact.Evidence.All(c => c.Material.Image == null),
                "轻量索引不带原图");
            var hydrated = store.ResolveReview(entry.Id,compact);
            check(hydrated.Evidence[0].Material.Image!.SequenceEqual(images[1].Image!), "重新解密的图像与采集时逐字节一致");
            var again = new PaperMatrix(store, store.List().Where(x => x.Id == entry.Id || x.Id == sample.Id).ToArray(), null);
            Display(again);
            again.ShowEvidence(entry.Id,2,compact.Evidence[0].Key);
            until(() => again.Proof.Children.Count > 0 && again.GoEvidence.IsEnabled, "重开对比表可核查原图");
            click(again.GoEvidence);
            check(again.RequestedEvidence?.CropId == images[1].CropId, "点击角标定位到原表");
            var proofPath = Path.Combine(folder,"对比证据教学样例");
            foreach (var format in new[]{ ".feishu.docx", ".docx", ".pdf", ".md" })
            {
                var path = proofPath + format;
                finish(NotebookExport.WriteResearchAsync(path, comparison, format.Contains("feishu"), default,
                    p => NotebookFormula.Render(p,window.Dispatcher,default)));
                check(File.Exists(path) && new FileInfo(path).Length > 400, "证据附录导出 " + format);
                if (format.EndsWith(".docx"))
                {
                    using var evidenceZip = ZipFile.OpenRead(path);
                    var xml = XDocument.Load(evidenceZip.GetEntry("word/document.xml")!.Open());
                    var content = xml.Root!.Value;
                    check(new[]{"〔A1〕","〔A2〕","〔A3〕","〔B1〕"}.All(code => content.Split(code).Length == 3)
                        && !content.Contains(folder) && content.Contains("对比证据与出处"), "Word 表内四个编号与文末证据一一对应");
                    check(xml.Descendants().Count(x => x.Name.LocalName == "inline") == 3 &&
                        xml.Descendants().Count(x => x.Name.LocalName == "tc") == 18, "内嵌三张原图和原生可编辑表格");
                }
                if (format == ".md")
                    check(File.ReadAllText(path).Contains("〔A1〕") && File.ReadAllText(path).Contains("〔B1〕"), "Markdown 编号随文保留");
            }
            finish(window.ShowShelfAsync(true));
            check(window.Home.Shelf.Results.Items.Count == 1, "独立笔记本与文献分开管理");
            window.Home.Shelf.Query.Text = "分类器 A";
            finish(window.Home.Shelf.FilterAsync(false));
            check(window.Home.Shelf.Results.Items.Count == 1, "数据表格内全文检索");
            finish(window.ShowShelfAsync(false));
            var originalCount = store.List().Count;
            var studyA = Path.Combine(folder, "batch-a.md");
            var studyB = Path.Combine(folder, "batch-b.md");
            File.WriteAllText(studyA, "# Data Shift\n\nVersion One from a reader study.");
            File.Copy(studyA, studyB,true);
            finish(window.ImportLibraryAsync([studyA, studyB, source, studyA, studyB + ".missing"]));
            check(store.List().Count == originalCount + 1 && window.Home.Shelf.Status.Text.Contains("重复 3 篇"),
                "同批次和库中已有的原件按内容去重，单个错误不影响其余导入");
            var a = store.List().First(x => x.Title == "Data Shift");
            finish(window.OpenLibraryAsync(new(a,"")));
            window.Ruler.Value = 1;
            Settle();
            var previous = window.CurrentItem!.Stamp;
            finish(window.CommitAsync());
            check(window.CurrentItem!.Stamp == previous, "只改阅读位置不占历史版本");
            var speed = new NotebookWindow(store, new ResearchNotebook("组会原始材料",
                [new NoteItem { Kind = NoteElement.Text, Body = "暂留光标的位置" }])) { Width = 1060, Height = 720 };
            Display(speed);
            Settle();
            speed.Body.Select(2,2);
            window.RememberNotebook(speed,true);
            finish(window.FollowAsync(images[1]));
            check(window.PageNotes.Active?.Id == images[1].CropId, "整理稿定位回另一篇论文的原图");
            finish(window.ChoosePadAsync(true));
            check(speed.Book.Items.Count == 2 && speed.Book.Items[1].CropId == images[1].CropId && speed.Entry != null,
                "快速追加只送当前原表并保存");
            check(speed.Current?.Kind == NoteElement.Text && speed.Body.SelectionStart == 2 && speed.Body.SelectionLength == 2,
                "追加时保留笔记当前条目与选区");
            finish(window.ChoosePadAsync(true));
            check(speed.Book.Items.Count == 2 && window.Status.Text.Contains("收过"), "反复按快速追加不重复加入相同表格");
            finish(window.FollowAsync(passage));
            check(window.Current?.Block.Id == passage.Block && window.CurrentItem!.Id == sample.Id,
                "整理稿定位回另一篇论文的段落");
            finish(window.ChoosePadAsync(true));
            check(store.Load(speed.Entry!.Id).Notebook?.Items.Last().Block == passage.Block, "跨论文继续追加原文到同一本研究笔记");
            var idForWriting = speed.Entry.Id;
            var lastVersion = speed.Entry.Stamp;
            speed.Body.Select(3,2);
            speed.Close();
            var resumeEntry = store.List().Single(it => it.Id == idForWriting);
            check(resumeEntry.Stamp == lastVersion && resumeEntry.Writing is { Offset: 3, Length: 2, Number: 1 },
                "关闭时只更新加密光标，未多占历史版本");
            var resumeDraft = new NotebookWindow(store,store.Load(idForWriting).Notebook!, resumeEntry);
            Display(resumeDraft);
            Settle();
            check(resumeDraft.Body.SelectionStart == 3 && resumeDraft.Body.SelectionLength == 2 && resumeDraft.Body.Text.Contains("光标"),
                "重新打开笔记恢复条目、正文选区和光标");
            resumeDraft.Close();
            click(window.Brand);
            until(() => window.Home.ResumePad.IsVisible && window.Home.PadTitle.Text == resumeEntry.Title, "回访时可从书桌续写最近笔记");
            Capture(window,"desk-writing");
            var longList = Enumerable.Range(0,1250).Select(i => new NoteItem { Kind = NoteElement.Text,
                Title = $"测试记录 {i+1}", Body = $"Independent text for item {i+1}." }).ToArray();
            var longPad = new NotebookWindow(store,new ResearchNotebook("长笔记检查",longList)) { Width = 880, Height = 590 };
            Display(longPad);
            Settle();
            longPad.GoTo(longList[^1].Id);
            until(() => longPad.EditPane.IsVisible && longPad.Body.Text == longList[^1].Body, "长稿定位到第 1250 项");
            check(longPad.MainScroll.ItemContainerGenerator.ContainerFromIndex(0) == null &&
                longPad.MainScroll.ItemContainerGenerator.ContainerFromIndex(1249) != null, "千项笔记只建立视口附近的界面");
            longPad.Body.Text = "末段临时批注";
            longPad.GoTo(longList[9].Id);
            until(() => longPad.EditPane.IsVisible && longPad.Body.Text == longList[9].Body, "跨大段虚拟列表复用编辑器");
            check(longPad.Book.Items[^1].Body == "末段临时批注", "跨大纲跳转保留编辑结果");
            longPad.Close();
            finish(window.ShowShelfAsync(false));
            click(window.Home.Shelf.Private);
            until(() => store.Paused, "启用不留存模式");
            var before = store.List().Count;
            var privatePath = Path.Combine(folder, "private-temp.md");
            File.WriteAllText(privatePath, "A temporary file for local demonstrations.");
            finish(window.OpenAsync(privatePath));
            check(!window.CommitAsync().Result && before == store.List().Count, "暂停后新打开的内容不会存入本地文献库");
            store.SetPaused(false);
            window.CloseForExit();
        }
        finally
        {
            foreach (var pad in Application.Current.Windows.OfType<NotebookWindow>().ToArray()) pad.CloseForExit();
            if (window.IsVisible) window.CloseForExit();
            theme(false);
        }
    }
}
