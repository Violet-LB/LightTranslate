using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LightTranslate.App;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Translation;
using LightTranslate.Core.Text;
using LightTranslate.Infrastructure.Documents;
using LightTranslate.Infrastructure.Reading;
using LightTranslate.Infrastructure.Translation;

internal static class MarginChecks
{
    private static void MarginsExportCheck(ReadingSnapshot snapshot,PageAnnotation region)
    {
        var picked=NotebookMaterial.Collect(snapshot,Guid.NewGuid()).Single(n=>n.CropId==region.Id);
        if(picked.Translation!=region.MarginTranslation || picked.Body!=region.Comment ||
            !picked.Image!.SequenceEqual(region.Image)) throw new InvalidDataException("圈译收录信息不全");
    }

    internal sealed class OfflineModel : ITranslationService
    {
        public List<string> Sources { get; } = [];
        public Task<TranslationResult> TranslateAsync(string text, TranslationMode mode,
            TranslationServiceOptions options,IProgress<string>? progress,CancellationToken token)
        {
            lock(Sources)Sources.Add(text);
            var output = text.Contains("Abstract") ?
                "两个分类器可以取得相同的准确率，却犯下不同类型的错误。对 100 个样本中的 10 个正例，模型 A 全部漏检，模型 B 检出 8 个，同时误报了 8 个负例。二者的准确率均为 90%，召回率相差 80 个百分点。阅读总分时，应把类别分布与混淆矩阵中的原始计数放在一起核对。以上是用于说明分母差异的模拟数据。" :
                text.Contains("Fig. 1.") ? "图 1　两个模型的准确率相同，召回率不同。上方比较准确率，下方比较被检出的正例比例。" :
                text.Contains("Index Terms") ? "关键词　分类，精确率，召回率，类别不平衡，评估。" :
                text.Contains("Two classifiers") ? "两个分类器的准确率相同，却犯下了不同类型的错误。" : "原页取材测试译文";
            return Task.FromResult(TranslationResult.Paragraph(output));
        }
        public Task<string> ConvertToLatexAsync(LatexConversionRequest request,TranslationServiceOptions options,
            CancellationToken token)=>throw new NotSupportedException();
        public Task<ConnectionTestResult> TestConnectionAsync(TranslationServiceOptions options,
            CancellationToken token)=>throw new NotSupportedException();
    }
    internal static void Run(Action<bool,string> check,Action pump,Action<bool> theme,bool inspect)
    {
        var context=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        theme(false);
        var output=Path.GetFullPath("artifacts/reading-qa/v2");
        Directory.CreateDirectory(output);
        var store=inspect?null:new StudyLibrary(Path.Combine(output,"layout-library",Guid.NewGuid().ToString("N")));
        var fake=new OfflineModel();
        var registry=new DocumentReaderRegistry();
        var options=new TranslationServiceOptions {ApiKey="fake-only",Model="本地演示"};
        var services=new ReadingServices(new DocumentTranslator(registry.Readers,fake,()=>options),
            registry.PageRenderer,new DocumentExportService([new MarkdownDocumentExporter(),new PdfDocumentExporter(registry.Readers,registry.PageRenderer)]),
            new ReadingAssistant(fake,()=>options),()=>options,()=>new(),()=>0,_=>{},Library:store);
        var w=new ReadingWindow(services) { WindowStartupLocation=WindowStartupLocation.Manual,ShowActivated=false,
            ShowInTaskbar=false,Left=-22000,Top=-22000,Width=1390,Height=913 };
        var m=w.Margins;
        void Settle(){pump();w.UpdateLayout();pump();w.UpdateLayout();}
        void Until(Func<bool> condition,string label)
        {
            var sw=Stopwatch.StartNew();
            while(!condition()&&sw.Elapsed.TotalSeconds<30){pump();Thread.Sleep(10);}
            Settle();
            check(condition(),label+" "+w.Status.Text);
        }
        void Finish(Task task){Until(()=>task.IsCompleted,"异步调用");task.GetAwaiter().GetResult();}
        void Click(Button b)
        {
            check(b.IsEnabled && b.IsVisible,"按钮可用 "+b.Name);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
        }
        void Capture(string name)
        {
            Settle();
            if(!inspect) { ReadingWorkspaceChecks.Capture(w,name);return; }
            if (Environment.GetEnvironmentVariable("LIGHTTRANSLATE_CAPTURE")!=name) return;
            var root=(FrameworkElement)w.Content;
            var bmp=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
            bmp.Render(root);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
            using var buffer=new MemoryStream();
            png.Save(buffer);
            Console.WriteLine("VIEW_"+name+"="+Convert.ToBase64String(buffer.ToArray()));
        }
        try
        {
            w.Show();
            Settle();
            var src = inspect ? Environment.GetEnvironmentVariable("LIGHTTRANSLATE_CHECK_PDF")! :
                Path.GetFullPath("tests/assets/paper-margins.pdf");
            Finish(w.OpenAsync(src));
            var layout=w.Snapshot().Layout;
            var blocks=ReadingGuide.VisibleBlocks(layout);
            var first=blocks.Where(b=>b.PageNumber==1).ToArray();
            var preview=inspect?Environment.GetEnvironmentVariable("LIGHTTRANSLATE_PREVIEW_TEXT"):null;
            if (preview!=null)
            {
                // 可选本机试排。只读取显式提供的测试译文，不向文献库或翻译服务写入。
                var labels=System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,string>>(preview)!;
                var translated=layout.WithBlocks(first.Where(b=>labels.ContainsKey(b.Kind.ToString())).Select(b=>
                    b with {Translation=labels[b.Kind.ToString()],Status=DocumentBlockStatus.Done}));
                var copy=w.Snapshot() with {Layout=translated,Appearance=new ReadingAppearance { PdfMargins=true }};
                Finish(w.LoadTransferredAsync(copy));
                Until(()=>m.IsVisible && m.Original.Source!=null,"试排载入原页");
                var abstractBlock=first.Single(b=>b.Kind==DocumentBlockKind.Abstract);
                m.SelectAt(new(abstractBlock.Rect.CenterX,abstractBlock.Rect.CenterY));
                Settle(); Click(m.StayOpen);
                var figureText=first.Single(b=>b.Kind==DocumentBlockKind.FigureCaption);
                m.SelectAt(new(figureText.Rect.CenterX,figureText.Rect.CenterY));
                Settle();
                m.Viewport.ScrollToHome();
                Capture("layout-preview");
                using var file=new MemoryStream();
                MarginPdf.Write(file,w.Snapshot(),default);
                var binary=file.ToArray();
                using(var pdf=UglyToad.PdfPig.PdfDocument.Open(binary))
                {
                    check(pdf.NumberOfPages==1 && pdf.GetPage(1).Text.Contains("85.10%") && pdf.GetPage(1).Text.Contains("90.23%"),"试排文本可检索");
                }
                Console.WriteLine("EXPORT_PDF="+Convert.ToBase64String(binary));
            }
            Console.WriteLine("page1 "+string.Join(" ",first.Select(b=>b.Kind+"("+b.Text.Length+")")));
            Console.WriteLine("all "+string.Join(" ",blocks.GroupBy(b=>b.Kind).Select(g=>g.Key+"="+g.Count())));
            check(first[0].Kind==DocumentBlockKind.Title && first[1].Kind==DocumentBlockKind.Author, "跨栏标题与作者独立");
            var lead=first.Single(b=>b.Kind==DocumentBlockKind.Abstract);
            var caption=first.Single(b=>b.Kind==DocumentBlockKind.FigureCaption);
            check(first.Any(b=>b.Text=="I. INTRODUCTION" && b.Kind==DocumentBlockKind.Heading) &&
                first.Any(b=>b.Kind==DocumentBlockKind.Keywords),"独立引言和关键词");
            check(!lead.Text.Contains("Fig. 1.") && !caption.Text.Contains("Abstract") &&
                lead.Rect.Right < caption.Rect.Left && first.Count(b=>b.Kind==DocumentBlockKind.Figure)==1,
                "整幅原图与左右栏独立");
            check(layout.Blocks.All(b=>b.Rect.Top>=0),"无页外残字");
            if(!m.IsVisible) Click(w.MarginView);
            Until(()=>m.Original.Source!=null && m.IsVisible,"原 PDF 显示");
            void Pick(DocumentBlock b){m.SelectAt(new(b.Rect.CenterX,b.Rect.CenterY));Settle();}
            Pick(lead);
            check(m.Selected?.Key==lead.Id && m.Note.IsVisible && fake.Sources.Count==0,"先预览，点选不联网");
            Capture("margin-first");
            Click(m.Leave);
            check(w.ReadingPane.IsVisible && w.Links.Items.Count>=4,"返回带目录的正文");
            Capture("paper-structure");
            if(inspect)return;
            Click(w.MarginView);
            Until(()=>m.IsVisible&&m.Original.Source!=null,"恢复页边");
            Pick(lead);
            Click(m.Translate);
            Until(()=>!w.Busy && m.Translated.Text.Contains("分类器"),"翻译原文单段");
            Click(m.Write);
            m.Comment.Text="读这类论文时，先看分母和正例数。";
            check(w.Snapshot().Notes.Any(n=>n.Comment==m.Comment.Text),"页边个人评论与原文分开保存");
            Pick(caption);
            Click(m.Translate);
            Until(()=>!w.Busy && m.Translated.Text.Contains("图 1"),"图注翻译");
            Pick(lead);
            Capture("margin-translation");
            check(m.TwoSided && m.NoteOnLeft && Canvas.GetLeft(m.Note)<Canvas.GetLeft(m.Paper) &&
                Canvas.GetLeft((FrameworkElement)m.Others.Children[0])>=Canvas.GetLeft(m.Paper)+m.Paper.ActualWidth-2,
                "双栏原文两侧分别放置摘要和图注");
            Click(m.StayOpen);
            Pick(caption);
            check(!m.NoteOnLeft && w.Snapshot().ExpandedMargins.Contains(lead.Id),
                "聚焦图注时保留固定展开的摘要");
            Click(m.SwitchLane);
            check(m.NoteOnLeft && w.Snapshot().LeftMargins[caption.Id],"单卡从右边移到左边并记住位置");
            var sibling = (FrameworkElement)m.Others.Children[0];
            check(Canvas.GetTop(m.Note) >= Canvas.GetTop(sibling)+sibling.ActualHeight-1,
                "同侧避让保持卡片互不遮挡");
            Click(m.SwitchLane);
            check(!m.NoteOnLeft,"单卡回到右侧");
            Click(m.OpenAll);
            Capture("margin-both");
            Click(m.OpenAll);
            m.LayoutMode.SelectedIndex=2;Settle();
            check(!m.TwoSided&&m.NoteOnLeft,"所有译注可以统一放在左侧");
            m.LayoutMode.SelectedIndex=3;Settle();
            check(!m.TwoSided&&!m.NoteOnLeft,"所有译注可以统一放在右侧");
            m.LayoutMode.SelectedIndex=0;Settle();
            Pick(lead);
            check(m.Count>=2 && m.Others.Children.Count>=1,"同页多条译注");
            check(fake.Sources.All(x=>!x.Contains("先看分母") && !x.Contains("Alex Lee")),"翻译没有捎带个人批注或其他文段");
            var rect=new ScreenRect(48,182,253,21);
            Finish(w.CircleAsync(1,rect));
            check(m.RegionText.IsVisible && m.RegionText.Text.Contains("Two classifiers") &&
                !m.RegionText.Text.Contains("Performance"),"窄选区不包含隔壁图中标签");
            Capture("margin-selection");
            m.RegionText.Text="Two classifiers achieve the same accuracy.";
            Click(m.Translate);
            Until(()=>!w.Busy && w.Snapshot().Annotations.Any(x=>x.IsMargin),"圈译进入原页笔记");
            m.Comment.Text="对照原表";
            var region=w.Snapshot().Annotations.Single(x=>x.IsMargin);
            check(fake.Sources.Last()=="Two classifiers achieve the same accuracy." && region.Comment==m.Comment.Text &&
                region.Quote==fake.Sources.Last() && region.MarginTranslation.Contains("分类器") && region.Image.Length>200,
                "覆盖原图、选区校正、独立译文和笔记");
            Capture("margin-saved");
            var marks = m.Numbers.Children.OfType<Button>().OrderBy(b=>Canvas.GetTop(b)).ToArray();
            check(marks.Length==3 && Canvas.GetTop(marks[1]) >= Canvas.GetTop(marks[0])+marks[0].Height,
                "重叠选区的原页编号不互相遮挡");
            Click(m.SwitchLane);
            check(!m.NoteOnLeft,"圈译可以单独拖换侧边");
            Click(m.StayOpen);
            check(ReadingNoteWriter.Write(w.Snapshot()).Contains(region.MarginTranslation) &&
                NotebookExport.Contents(w.Snapshot()).Any(p=>p.Text.Contains(region.MarginTranslation)), "保留圈译的 Markdown 和 Word 内容");
            Click(m.Next);
            Until(()=>m.CurrentPage==2 && m.Original.Source!=null,"翻至跨栏表格页");
            check(m.Auto.IsChecked==false && fake.Sources.Count==3,"翻页不会自动请求模型");
            Click(m.Previous);
            Until(()=>m.CurrentPage==1 && m.Original.Source!=null,"回原页");
            Pick(lead);
            var normal=m.Paper.Width;
            Click(m.Bigger);check(m.Paper.Width>normal,"放大原始 PDF");
            Click(m.Zoom);
            w.Width=894;w.Height=612;
            Settle();Capture("margin-compact");
            check(m.Note.ActualWidth>190 && Canvas.GetLeft(m.Note)+m.Note.ActualWidth<=m.Sheet.Width+1,"窄窗中译注保留在页边");
            Finish(w.CommitAsync(true));
            var restored=store!.Load(w.CurrentItem!.Id).Paper!;
            check(restored.Appearance.PdfMargins && restored.Annotations.Single(x=>x.Id==region.Id).MarginTranslation==region.MarginTranslation,
                "本机加密库重开仍保留圈译");
            check(restored.ExpandedMargins.Count==2 && restored.LeftMargins.Values.Count(v=>!v)==2,
                "固定状态和每条译注的左右选择存入加密库");
            w.Width=1390;w.Height=913;
            Finish(w.OpenAsync(src));
            Until(()=>m.IsVisible && m.Original.Source!=null,"重开后恢复原页译注模式");
            m.SelectAt(new ScreenPoint(region.Bounds.CenterX,region.Bounds.CenterY));Settle();
            check(m.Selected?.Comment=="对照原表" && !m.NoteOnLeft && m.Translated.Text==region.MarginTranslation,
                "重新点选原框可在同侧找到旧译和个人笔记");
            Click(m.TakePage);
            check(w.PageNotes.Active?.Id==region.Id && w.PageNotes.IsVisible,"页边原图转入原页笔记");
            PictureViewerChecks.Inspect(w, w.PageNotes.ImagePaper, w.PictureDetail, Settle, check, "page-note-detail");
            check(w.PageNotes.Active?.Id == region.Id && w.PageNotes.Comment.Text == "对照原表", "大图关闭后仍编辑同一条原页笔记");
            Click(w.MarginView);
            check(m.IsVisible && m.Selected?.Area==true, "从原页笔记原位返回圈译");
            MarginsExportCheck(w.Snapshot(),region);
            var annotated=Path.Combine(output,"页边译注教学样例.pdf");
            Finish(w.ExportToAsync(annotated,"MarginPdf"));
            check(File.Exists(annotated) && w.Status.Text.Contains("已导出"),"页边译注 PDF 可保存");
            using(var pdf=UglyToad.PdfPig.PdfDocument.Open(annotated))
            {
                check(pdf.NumberOfPages==1 && pdf.GetPage(1).Width>1000,"仅导出有译文和笔记的原页，两侧加宽");
                var visible=pdf.GetPage(1).Text;
                check(visible.Contains("Accuracy") && visible.Contains("对照原表") && visible.Contains("先看分母") &&
                    visible.Contains("召回率"),"原文、双侧译文和个人笔记保留为可检索文字");
            }
            var word=Path.Combine(output,"页边译注教学样例.feishu.docx");
            Finish(NotebookExport.WriteFeishuAsync(word,w.Snapshot(),default));
            using(var zip=System.IO.Compression.ZipFile.OpenRead(word))
            {
                var body=System.Xml.Linq.XDocument.Load(zip.GetEntry("word/document.xml")!.Open()).Root!.Value;
                check(body.Contains(region.MarginTranslation) && body.Contains(region.Comment) &&
                    body.Contains(region.Quote) && zip.Entries.Any(e=>e.FullName.StartsWith("word/media/")),
                    "飞书版保留圈选原图、已校原文、译文和个人批注");
            }
            var modelCount=fake.Sources.Count;
            m.Auto.IsChecked=true;
            var another=first.First(b=>b.Kind==DocumentBlockKind.Keywords);
            Pick(another);
            Until(()=>!w.Busy && fake.Sources.Count==modelCount+1 && m.Translated.Text.Contains("关键词"),
                "主动开启后译当前段");
            Pick(another);
            check(fake.Sources.Count==modelCount+1,"不会因重复点选而重复发送");
            var oldRow=lead with {Id="p1-b1",Text="Abstract with merged caption and introduction",Kind=DocumentBlockKind.Body,
                Translation="旧排版里的混合译文",Status=DocumentBlockStatus.Done,Rect=lead.Rect.Union(caption.Rect)};
            var beforeLayout=layout with {LayoutRevision=0,Blocks=new[] {oldRow}.Concat(layout.Blocks.Where(b=>b.PageNumber>1)).ToArray()};
            var before=new ReadingSnapshot {Layout=beforeLayout,SourceDigest=w.Snapshot().SourceDigest,CurrentBlockId=oldRow.Id,
                Annotations=[region], Notes=[new(oldRow.Id,"要点","旧稿按语")]};
            var entry=store.Save(new StudyData(before,null),null,true);
            Finish(w.OpenLibraryAsync(new(entry,"")));
            Until(()=>!w.Busy && w.Legacy.IsVisible && m.IsVisible,"旧论文第一次打开更新结构");
            check(m.Auto.IsChecked==false,"自动请求权限不跨文献");
            var upgraded=store.Load(entry.Id).Paper!;
            check(upgraded.Previous.Single().Translation==oldRow.Translation &&
                upgraded.Previous.Single().Note!.Comment=="旧稿按语" && upgraded.Annotations.Single().Id==region.Id,
                "旧译待核对，选区与旧批注未丢失");
            check(upgraded.Layout.Blocks.All(b=>b.Translation==null) &&
                ReadingGuide.VisibleBlocks(upgraded.Layout).First().Kind==DocumentBlockKind.Title,
                "不能按旧段号把混排译文放到新段落");
            check(store.Load(entry.Id,entry.Stamp).Paper!.Layout.LayoutRevision==0,"原版本可恢复");
            var latest=store.List().Single(x=>x.Id==entry.Id);
            Finish(w.OpenLibraryAsync(new(latest,"")));
            check(w.Snapshot().Previous.Count==1 && w.CurrentItem?.Stamp==latest.Stamp,
                "第二次打开不会重复重排或重复归档");
            check(fake.Sources.Count==modelCount+1,"重排过程没有请求翻译服务");
            var resumed=new ReadingWindow(services) {WindowStartupLocation=WindowStartupLocation.Manual,ShowActivated=false,
                ShowInTaskbar=false,Left=-22600,Top=-21600,Width=1160,Height=776};
            try
            {
                resumed.Show();
                Finish(resumed.ContinueLastPaperAsync());
                check(resumed.CurrentItem!=null && resumed.Margins.IsVisible,"显式续读恢复页边阅读模式");
            }
            finally {resumed.CloseForExit();}

            // 移动文件时用全新的加密测试库，不依赖、不写入实际的用户文献库。
            var moves = new StudyLibrary(Path.Combine(output, "moved-library", Guid.NewGuid().ToString("N")));
            var missing = Path.Combine(output, "missing-" + Guid.NewGuid().ToString("N") + ".pdf");
            var oldStudy = restored with { Layout = restored.Layout with { SourcePath = missing } };
            var oldEntry = moves.Save(new StudyData(oldStudy, null), null, true, initialTopic: "图文摘录");
            var digest = oldEntry.Digest;
            check(ReadingWindow.FindMovedOriginal([oldEntry], src, digest)?.Id == oldEntry.Id,
                "唯一失效本地来源可自动关联");
            check(ReadingWindow.FindMovedOriginal([oldEntry with { Location = src }], missing, digest) == null,
                "仍存在的来源不能改绑");
            check(ReadingWindow.FindMovedOriginal([oldEntry, oldEntry with { Id = Guid.NewGuid() }], src, digest) == null,
                "同文不同笔记有歧义时不自动合并");
            check(ReadingWindow.FindMovedOriginal([oldEntry with { Archived = true }], src, digest) == null &&
                ReadingWindow.FindMovedOriginal([oldEntry with { Title = "测试（恢复副本）" }], src, digest) == null &&
                ReadingWindow.FindMovedOriginal([oldEntry], src, "different") == null &&
                ReadingWindow.FindMovedOriginal([oldEntry], @"\\server\share\paper.pdf", digest) == null,
                "不改绑归档、恢复副本、不同内容或网络路径");
            var movedWindow = new ReadingWindow(services with { Library = moves })
            {
                WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false,
                ShowInTaskbar = false, Left = -22000, Top = -22000, Width = 1100, Height = 740
            };
            try
            {
                movedWindow.Show();
                Finish(movedWindow.OpenLibraryAsync(new(oldEntry, "")));
                check(movedWindow.MarginView.IsVisible && movedWindow.MarginView.ToolTip.ToString()!.Contains("关联") &&
                    movedWindow.PeekButton.Content.ToString() == "关联原件", "缺失原件时页边入口仍可发现");
                check(!movedWindow.Margins.IsVisible && movedWindow.Snapshot().Appearance.PdfMargins,
                    "缺件时保留原阅读偏好和笔记，不展示错误原页");
                ReadingWorkspaceChecks.Capture(movedWindow, "missing-original");
                Finish(movedWindow.OpenAsync(src));
                Until(() => movedWindow.Margins.IsVisible && movedWindow.Margins.Original.Source != null, "移动后打开原件恢复页边");
                var linked = moves.List().Single();
                check(linked.Id == oldEntry.Id && linked.Location == src && linked.Topic == oldEntry.Topic &&
                    linked.Stamp != oldEntry.Stamp, "改名后的同一份 PDF 沿用原文献，保留分类");
                check(moves.Load(linked.Id).Paper!.Annotations.Single(n => n.Id == region.Id).Comment == region.Comment &&
                    moves.Load(linked.Id, oldEntry.Stamp).Paper!.Layout.SourcePath == missing,
                    "重新关联保留原有图文笔记和可回退的旧路径");
                check(fake.Sources.Count == modelCount+1, "找回原件不向外发送文字");
            }
            finally { movedWindow.CloseForExit(); }
        }
        finally
        {
            w.CloseForExit();pump();
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }
}
