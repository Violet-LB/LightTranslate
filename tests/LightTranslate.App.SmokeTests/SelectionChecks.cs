using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LightTranslate.App;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
using LightTranslate.Infrastructure.Documents;
using LightTranslate.Infrastructure.Reading;
using LightTranslate.Infrastructure.Translation;

internal static class SelectionChecks
{
    private sealed class LocalModel : ITranslationService
    {
        internal int Calls;
        internal string Source="";
        public Task<TranslationResult> TranslateAsync(string text,TranslationMode mode,
            TranslationServiceOptions options,IProgress<string>? preview,CancellationToken token)
        { Calls++;Source=text;return Task.FromResult(TranslationResult.Paragraph("分类器")); }
        public Task<string> ConvertToLatexAsync(LatexConversionRequest request,TranslationServiceOptions options,
            CancellationToken token)=>throw new NotSupportedException();
        public Task<ConnectionTestResult> TestConnectionAsync(TranslationServiceOptions options,
            CancellationToken token)=>throw new NotSupportedException();
    }

    internal static void Run(Action<bool,string> check, Action pump,Action<bool> theme)
    {
        var previous=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        theme(false);
        var copies=new List<string>();
        var requests=new List<string>();
        var model=new LocalModel();
        var registry=new DocumentReaderRegistry();
        var options=new TranslationServiceOptions{Model="仅本机验证",ApiKey="test-only"};
        var services=new ReadingServices(new DocumentTranslator(registry.Readers,model,()=>options),
            registry.PageRenderer,new DocumentExportService([new MarkdownDocumentExporter()]),
            new ReadingAssistant(model,()=>options),()=>options,()=>new(),()=>0,_=>{},CopyText:copies.Add);
        var w=new ReadingWindow(services){Width=1390,Height=913,Left=-18500,Top=-18500,
            WindowStartupLocation=WindowStartupLocation.Manual,ShowInTaskbar=false};
        var m=w.Margins;
        w.ExcerptRequested+=(text,_,_)=>requests.Add(text);
        void Settle(){pump();w.UpdateLayout();pump();}
        void Wait(Func<bool> ready,string what)
        {
            var sw=Stopwatch.StartNew();
            while(!ready() && sw.ElapsedMilliseconds<12000){pump();Thread.Sleep(8);}
            Settle();check(ready(),what+" "+w.Status.Text);
        }
        void Click(Button button)
        {
            check(button.IsVisible && button.IsEnabled,"可见按钮 "+button.Name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Settle();
        }
        void Load(string path)
        {
            var open=w.OpenAsync(path);Wait(()=>open.IsCompleted,"加载");open.GetAwaiter().GetResult();
            if (!m.IsVisible) w.SetMargins(true);
            Wait(()=>m.IsVisible&&m.Original.Source!=null,"原页显示");
        }
        Point At(PdfGlyph g,double part=.5)
        {
            var info=w.Snapshot().Layout.Pages[m.CurrentPage-1];
            return new((g.Bounds.X+part*g.Bounds.Width)*(m.Paper.Width-2)/info.Width,
                g.Bounds.CenterY*(m.Paper.Height-2)/info.Height);
        }
        void Drag(Point a,Point b,bool box=false)
        {
            m.Viewport.Focus();m.BeginGesture(a,box,false);
            m.ExtendGesture(b);m.EndGesture(b);Settle();
        }
        try
        {
            w.Show(); Settle();
            if (Environment.GetEnvironmentVariable("LIGHTTRANSLATE_ACL_CHECK") is { Length:>0 } path)
            {
                Load(Path.GetFullPath(path));
                var layout=w.Snapshot().Layout;
                check(layout.PageCount==45 && m.TextLayer.Rows.Count>50,"公开双栏论文已载入");
                var testStore=new StudyLibrary(Path.GetFullPath("artifacts/reading-qa/topics-"+Guid.NewGuid().ToString("N")));
                testStore.Save(new StudyData(w.Snapshot(),null),null,true);
                var classified=testStore.Catalog().Single();
                check(classified.Category=="医疗大模型" && classified.Topic=="" && classified.SmartReason.Length>0,
                    "论文题目及摘要自动归入医疗大模型");
                var shelf=new LibraryPanel { Library=testStore };
                var catalog=shelf.RefreshAsync(false,true);
                Wait(()=>catalog.IsCompleted,"分类加载完成");
                catalog.GetAwaiter().GetResult();
                check(shelf.Results.Items.Groups?.Count==1 && shelf.Topics.Items.Count==3 &&
                    ((LibraryMatch)shelf.Results.Items[0]).Item.Category=="医疗大模型","自动分类显示在分组和分类栏");
                // 仅写测试文献库，用示例标题覆盖自动分类、手动更正及恢复流程。
                foreach (var title in new[] { "Speculative Decoding for Efficient Language Models",
                    "Medical Visual Question Answering with Multimodal Models", "A Note on General Methods" })
                    testStore.Save(new StudyData(ReadingSnapshot.FromText("# "+title,title),null),null,true);
                var desk=new ReadingWindow(services with { Library=testStore }) { Width=1370,Height=850,
                    WindowStartupLocation=WindowStartupLocation.Manual,ShowInTaskbar=false,Left=-18000,Top=-18000 };
                try
                {
                    desk.Show();Settle();
                    var openShelf=desk.ShowShelfAsync(false);
                    Wait(()=>openShelf.IsCompleted && desk.Home.Shelf.Results.Items.Count==4,"打开带示例的分类文献库");
                    var panel=desk.Home.Shelf;
                    check(panel.Results.Items.Groups?.Count==4 && panel.Topics.Items.Count==5,"智能分组与未分类同时显示");
                    ReadingWorkspaceChecks.Capture(desk,"smart-catalog");
                    var move=panel.FileItemsAsync([classified.Id],"项目甲");
                    Wait(()=>move.IsCompleted && testStore.Catalog().Any(i=>i.Id==classified.Id && i.Category=="项目甲"),"手工纠正分组");
                    var auto=panel.FileItemsAsync([classified.Id],"恢复智能分类");
                    Wait(()=>auto.IsCompleted && testStore.Catalog().Any(i=>i.Id==classified.Id && i.Category=="医疗大模型"),"恢复智能分类");
                    desk.Home.SetPage("Home"); Settle();
                    desk.Home.UpdateRecent(testStore.Catalog(),false);Settle();
                    ReadingWorkspaceChecks.Capture(desk,"smart-desk");
                }
                finally {desk.CloseForExit();Settle();}
                var summary=m.AbstractBlock!;
                foreach (var y in new[]{226,253,315,429,481})
                {
                    m.SelectAt(new(175,y));Settle();
                    check(m.Selected?.Key==summary.Id && m.Selected.Bounds.Right<285,"点摘要标题及任意行对应同一个段落");
                }
                check(model.Calls==0,"预览摘要不联网");
                ReadingWorkspaceChecks.Capture(w,"acl-abstract");
                Click(m.Translate);Wait(()=>!w.Busy && model.Calls==1,"摘要进入本地模拟服务");
                check(model.Source.StartsWith("Despite strong medical") && model.Source.EndsWith("substantially improves robustness.")
                    && model.Source.Length>850 && !model.Source.Contains("Introduction") && !model.Source.Contains("particular, models"),
                    "摘要首尾完整，排除引言和右栏 "+model.Source.Length);
                var body=m.TextLayer.Rows.Where(l=>l.Bounds.Top>591 && l.Bounds.Bottom<645 && l.Column==0).ToArray();
                check(body.Length==4,"左栏四行独立");
                var ratio=(m.Paper.Width-2)/layout.Pages[0].Width;
                m.Viewport.ScrollToVerticalOffset(360);Settle();
                Drag(At(body[0].Glyphs[0],.02),new(440*ratio,body[^1].Bounds.CenterY*ratio));
                check(m.TextSelection is { Lines.Length:4 } range && range.Bounds.Right<300 && !range.Text.Contains("introduce") &&
                    range.Text.Contains("expert-level") && range.Text.Contains("benchmarks"),"光标拖入右栏仍只取左栏正文");
                ReadingWorkspaceChecks.Capture(w,"acl-column");
                m.SelectAt(new(133,610));Settle();
                check(m.Selected is { Bounds.Right:<300 } && !m.Selected.Source.Contains("contributions"),"点选正文没有混入右栏");
                m.Comment.Text="验证页边批注";Settle();
                check(w.Snapshot().Notes.Any(n=>n.Comment=="验证页边批注"),"直接输入产生段落笔记");
                Wait(()=>m.AfterImage.Source!=null,"预读第二页");
                m.Viewport.ScrollToVerticalOffset(Canvas.GetTop(m.After)-m.Viewport.ViewportHeight*.50);Settle();
                ReadingWorkspaceChecks.Capture(w,"acl-seam");
                m.Viewport.ScrollToVerticalOffset(Canvas.GetTop(m.After)-100);Settle();
                Wait(()=>m.CurrentPage==2&&m.Original.Source!=null,"连续滚动到第二页");
                // 第二页是一张通栏宽图，下面紧接图注和双栏正文。
                var plate=layout.Blocks.First(b=>b.PageNumber==2 && b.Kind==DocumentBlockKind.Figure && b.Rect.Width>350);
                var caption=layout.Blocks.First(b=>b.PageNumber==2 && b.Kind==DocumentBlockKind.FigureCaption);
                w.Width=1896;w.Height=1030;Settle();
                w.MarginPage(2);Wait(()=>m.CurrentPage==2 && m.Original.Source!=null,"宽屏看第二页");
                m.Viewport.ScrollToVerticalOffset(m.PageTop+40);Settle();
                m.ZoomTo("More");m.ZoomTo("More");Settle();
                var fullWidth=layout.Pages[1].Width;
                var wideScale=(m.Paper.Width-2)/fullWidth;
                var topLeft=m.Overlay.TranslatePoint(new Point(),m.Viewport);
                var rightEdge=m.SidePaper.TranslatePoint(new Point(),m.Viewport).X;
                var graphicEnd=topLeft.X+plate.Rect.Right*wideScale;
                var captionEnd=topLeft.X+caption.Rect.Right*wideScale;
                Console.WriteLine($"page={m.CurrentPage} viewport={m.Viewport.ViewportWidth} pageLeft={topLeft.X} pageWidth={m.Paper.ActualWidth} rightLane={rightEdge} figureRight={graphicEnd} captionRight={captionEnd} offset={m.Viewport.HorizontalOffset}");
                ReadingWorkspaceChecks.Capture(w,"acl-zoom-140");
                check(m.CurrentPage==2 && rightEdge>=graphicEnd && rightEdge>=captionEnd &&
                      captionEnd<=m.Viewport.ViewportWidth && topLeft.X+caption.Rect.Left*wideScale>0,
                      "放大至 140% 后宽图、图注仍完整可见，空白边栏不能盖住正文");
                Click(m.Dismiss);
                m.ZoomTo("More");m.ZoomTo("More");Settle();
                var largeScale=(m.Paper.Width-2)/fullWidth;
                var large=m.Overlay.TranslatePoint(new Point(),m.Viewport);
                check(large.X+caption.Rect.Left*largeScale>0 &&
                    large.X+caption.Rect.Right*largeScale<m.Viewport.ViewportWidth,"180% 两侧图注可见");
                var figurePoint=new Point(plate.Rect.Right*largeScale-5,plate.Rect.CenterY*largeScale);
                check(w.InputHitTest(m.Overlay.TranslatePoint(figurePoint,w)) is System.Windows.Media.Visual hit &&
                    (hit==m.Overlay || m.Overlay.IsAncestorOf(hit)),"右侧图框可直接点选");
                ReadingWorkspaceChecks.Capture(w,"acl-zoom-180");
                m.ZoomTo("Width"); Settle();
                w.Width=1390;w.Height=913;Settle();
                w.MarginPage(2);Wait(()=>m.CurrentPage==2 && m.Original.Source!=null,"返回适宽");
                m.Auto.IsChecked=true;
                m.SelectAt(new(310,180));Settle();
                Wait(()=>!w.Busy && m.PicturePreview.Source!=null,"直接点击整图出现页边图文笔记");
                m.Comment.Text="对照图中各个回合，记录判断变化。";Settle();
                check(model.Calls==1 && w.Snapshot().Annotations.Any(n=>n.Page==2 && n.Kind==AnnotationKind.Figure &&
                    n.Comment==m.Comment.Text),"图文笔记不自动送译");
                ReadingWorkspaceChecks.Capture(w,"acl-picture");
                m.Auto.IsChecked = false;
                w.MarginPage(31);
                Wait(() => m.CurrentPage == 31 && m.Original.Source != null, "短双栏正文和通栏表格混排");
                var left = m.TextLayer.Rows.Where(l => l.Bounds.CenterY is > 137 and < 180 && l.Column == 0).ToArray();
                var right = m.TextLayer.Rows.Where(l => l.Bounds.CenterY is > 137 and < 180 && l.Column == 1).ToArray();
                check(left.Length == 3 && right.Length == 3, "仅有三行对齐的左右栏独立");
                Drag(At(left[0].Glyphs[0], .02), At(right[^1].Glyphs[^1], .9));
                check(m.TextSelection is { Lines.Length: 3 } partial && partial.Bounds.Right < 300 &&
                    partial.Text == m.RegionText.Text, "短正文拖入对栏，页边仍保留本栏三行");
                var oldBlock = new DocumentBlock
                {
                    Id = "unchanged", PageNumber = 31, Kind = DocumentBlockKind.Body,
                    Text = "Previously combined columns", Rect = new ScreenRect(70, 137, 460, 40)
                };
                var currentLayout = w.Snapshot().Layout;
                m.Display(services.Renderer, currentLayout, 31, [oldBlock], [], null,
                    new Dictionary<string, double>(), new Dictionary<string, bool>(), new HashSet<string>(),
                    MarginSides.Both, false, false);
                Wait(() => m.Original.Source != null && m.TextLayer.Rows.Count > 20, "旧版合栏页面重开");
                var untouched = w.Snapshot().Annotations.Count;
                var picked = right[1].Glyphs[2].Bounds;
                m.SelectAt(new(picked.CenterX, picked.CenterY));
                Settle();
                check(m.InlineSelection && m.TextSelection?.Bounds.Left > 300 && m.TextSelection.Lines.Length == 3 &&
                    m.RegionText.Text == m.TextSelection.Text && w.Snapshot().Annotations.Count == untouched,
                    "旧版跨栏正文单击只放入右栏，不改写已存笔记");
                var tableCaption = layout.Blocks.Single(t => t.PageNumber == 31 && t.Kind == DocumentBlockKind.TableCaption);
                var bottom = m.TextLayer.Rows.Single(l => l.Bounds.CenterY > 472 && l.Bounds.CenterY < 482);
                var tip = bottom.Glyphs[^1].Bounds;
                check(m.TextLayer.ParagraphAt(new(tip.CenterX, tip.CenterY), tableCaption.Rect) is { Lines.Length: 2 },
                    "从短尾行也能选整条通栏表注");
                var cell = m.TextLayer.Rows.Where(l => l.Bounds.CenterY is > 520 and < 550 &&
                    l.Bounds.Left > 145 && l.Bounds.Right < 280).ToArray();
                check(cell.Length == 3, "表格三个换行各自保留独立单元格");
                Drag(At(cell[0].Glyphs[0], .02), new(420 * ratio, cell[^1].Bounds.CenterY * ratio));
                check(m.TextSelection is { Lines.Length: 3 } tablePart && tablePart.Bounds.Left > 145 &&
                    tablePart.Bounds.Right < 280 && tablePart.Text == m.RegionText.Text,
                    "跨行拖选只取本格内容");
                w.MarginPage(38);
                Wait(() => m.CurrentPage == 38 && m.Original.Source != null, "并排示例框");
                var twoBoxes = m.TextLayer.Rows.Where(l => l.Bounds.CenterY is > 225 and < 270).ToArray();
                check(twoBoxes.Length >= 8 && twoBoxes.All(l => l.Bounds.Right < 300 || l.Bounds.Left > 300),
                    "左右并排图内案例不再合成一行");
                return;
            }
            Load(Path.GetFullPath("tests/assets/paper-margins.pdf"));
            var lines=m.TextLayer.Rows;
            check(lines.Count>20,"有可选择的文字层");
            var row=lines.First(l=>string.Concat(l.Glyphs.Select(g=>g.Text)).Contains("Twoclassifiers"));
            var index=lines.ToList().IndexOf(row);
            var start=string.Concat(row.Glyphs.Select(g=>g.Text)).IndexOf("Two",StringComparison.Ordinal);
            var a=At(row.Glyphs[start],.1);
            var b=At(row.Glyphs[start+13],.9);
            var word=At(row.Glyphs[start+5]);
            var c=At(row.Glyphs[^1],.9);
            var prior=m.Selected?.Key;
            Drag(a,b);
            check(m.Viewport.IsKeyboardFocused,"焦点留在原页");
            check(m.TextSelection?.Text=="Two classifiers" && m.TextSelection.Lines.Length==1,"行内精确选择");
            check(m.SelectionInk.Data!=null&&m.TextTools.IsVisible,"高亮和操作栏");
            check(model.Calls==0&&requests.Count==0&&m.Selected?.Key==prior,"未请求翻译，原译卡不变");
            check(w.PaperTextKey(Key.C,ModifierKeys.Control)&&copies.Last()=="Two classifiers","Ctrl+C 只复制选区");
            Click(m.CopyText);check(copies.Count==2 && copies.Last()=="Two classifiers","复制按钮");
            ReadingWorkspaceChecks.Capture(w,"pdf-selected-word");
            Drag(b,a);check(m.TextSelection?.Text=="Two classifiers","反向选择");
            Drag(At(row.Glyphs[start+3],.1),At(row.Glyphs[start+7],.9));
            check(m.TextSelection?.Text=="class","部分单词");
            var following=lines[index+1];
            Drag(a,At(following.Glyphs[^1],.9));
            check(m.TextSelection is {Lines.Length:2} && m.TextSelection.Text.StartsWith("Two classifiers")
                && !m.TextSelection.Text.Contains("Performance"),"跨行不串栏");
            var multi=m.TextSelection!.Text;
            ReadingWorkspaceChecks.Capture(w,"pdf-selected-lines");
            m.ZoomTo("More");m.ZoomTo("More");Settle();
            check(m.TextSelection?.Text==multi && m.SelectionInk.Data?.Bounds.Width>row.Bounds.Width,"缩放时高亮留在原文");
            m.ZoomTo("Width");Settle();
            Drag(At(following.Glyphs[^1],.9),a);check(m.TextSelection?.Text==multi,"跨行反选");
            check(w.PaperTextKey(Key.Escape,ModifierKeys.None)&&m.TextSelection==null&&m.IsVisible,"Esc 只取消划选");
            m.BeginGesture(word,false,true);m.EndGesture(word);Settle();
            check(m.TextSelection?.Text=="classifiers","双击选词");
            Click(m.FindText);Wait(()=>requests.Count==1,"查译");
            check(requests[0]=="classifiers" && model.Calls==0,"只查译选词");
            m.Auto.IsChecked=true;
            m.BeginGesture(word,false,false);m.EndGesture(word);
            m.BeginGesture(word,false,true);m.EndGesture(word);Settle();
            Wait(()=>requests.Count==2,"选中即译双击只查词");
            var t=Stopwatch.StartNew();
            while(t.ElapsedMilliseconds<System.Windows.Forms.SystemInformation.DoubleClickTime+90) {pump();Thread.Sleep(8);}
            check(model.Calls==0 && requests.Count==2&&requests[^1]=="classifiers","双击无整段提交");
            void Adjust(Point to)
            {
                m.BeginGesture(to, false, false, adjust: true);
                m.EndGesture(to);
                Settle();
            }
            Adjust(a);
            check(m.TextSelection?.Text == "Two classifiers" && m.TextTools.IsVisible, "Shift 单击向左补齐一个词");
            check(w.PaperTextKey(Key.Right, ModifierKeys.Shift) && m.TextSelection?.Text == "wo classifiers",
                "向右收短当前左边界");
            check(w.PaperTextKey(Key.Left, ModifierKeys.Shift) && m.TextSelection?.Text == "Two classifiers",
                "方向键逐字恢复选区");
            Adjust(At(following.Glyphs[^1], .9));
            var adjustingKey = m.Selected?.Key;
            check(m.InlineSelection && m.RegionText.Text == multi && m.TextSelection?.Text == multi,
                "从双击单词扩展到两行，页边选文同步");
            Adjust(b);
            check(m.InlineSelection && m.Selected?.Key == adjustingKey && m.RegionText.Text == "Two classifiers" &&
                w.PaperTextKey(Key.C, ModifierKeys.Control) && copies.Last() == m.RegionText.Text,
                "多行选文缩至单行时，复制与页边内容一致");
            check(w.PaperTextKey(Key.Down, ModifierKeys.Shift) && m.TextSelection?.Lines.Length == 2,
                "Shift 向下扩展到下一行");
            check(w.PaperTextKey(Key.Up, ModifierKeys.Shift) && m.TextSelection?.Lines.Length == 1,
                "Shift 向上收回上一行");
            check(w.PaperTextKey(Key.Escape, ModifierKeys.None) && m.TextSelection == null &&
                model.Calls == 0 && requests.Count == 2, "开启选中即译时调整不重复发送");
            m.BeginGesture(word, false, true);
            m.EndGesture(word);
            Adjust(a);
            t.Restart();
            while (t.ElapsedMilliseconds < System.Windows.Forms.SystemInformation.DoubleClickTime + 60)
            { pump(); Thread.Sleep(8); }
            check(m.TextSelection?.Text == "Two classifiers" && requests.Count == 2 && model.Calls == 0,
                "微调取消双击原词的待发送任务");
            m.Auto.IsChecked=false;
            Drag(a,c); check(m.TextSelection?.Text.StartsWith("Two classifiers")==true,"行末选择");
            Drag(a,b);Click(m.MarkText);check(m.RegionText.IsVisible && m.RegionText.Text.StartsWith("Two classifiers") &&
                !m.RegionText.Text.Contains("Abstract") && m.TextSelection==null,"选文进入页边只带选中字符");
            Click(m.Dismiss);
            Drag(a,At(following.Glyphs[^1],.9),true);
            Wait(()=>!w.Busy&&m.RegionText.IsVisible,"保留按住 Alt 拖框");
            check(m.TextSelection==null && m.RegionText.Text.Length>0 && model.Calls==0,"圈选和选字互斥");
            Click(m.Dismiss);m.BeginGesture(word,false,false);m.EndGesture(word);Settle();
            check(m.Selected?.Label=="摘要" && m.TextSelection==null,"单击选段");
            Click(m.Translate);Wait(()=>!w.Busy && m.Translated.Text=="分类器","译段成功");
            Drag(a,b);
            check(m.Translated.Text=="分类器"&&m.TextSelection?.Text=="Two classifiers","划词不替换段落译文");
            m.Translated.Focus();
            m.Translated.SelectAll();
            check(m.Translated.Selection.Text.Contains("分类器") && !w.PaperTextKey(Key.C,ModifierKeys.Control),
                "译文复制沿用文本框，不抢原页选区");
            m.Viewport.Focus();
            check(w.PaperTextKey(Key.C,ModifierKeys.Control|ModifierKeys.Shift) &&
                copies.Last().StartsWith("Two classifiers") && copies.Last().Contains("第 1 页"),"附定位复制仅含划选原文");
            w.MarginPage(2);Wait(()=>m.CurrentPage==2&&m.Original.Source!=null,"翻页");
            check(m.TextSelection==null && m.SelectionInk.Data==null && !m.TextTools.IsVisible &&
                !ReferenceEquals(m.TextLayer.Rows,lines),"翻页不保留旧选区");
            w.MarginPage(1);w.MarginPage(3);
            check(m.Loading.Text.Length == 0, "快速翻页不闪过居中加载文字");
            Wait(()=>m.CurrentPage==3 && m.Original.Source!=null,"快速翻页");
            check(m.Loading.Text.Length == 0, "末页预读成功后无过期提示");
            check(m.TextLayer.Rows.Any(l=>string.Concat(l.Glyphs.Select(g=>g.Text)).Contains("Appendix")),"仅最后一页取字");
            check(model.Calls==1&&requests.Count==2,"无额外请求");
            w.MarginPage(1);Wait(()=>m.CurrentPage==1 && m.Original.Source!=null,"回第一页");
            Drag(a,b);check(m.ExpandPassage(),"三击选整段");
            check(m.TextSelection!.Text.StartsWith("Abstract") && m.TextSelection.Text.EndsWith("empirical performance claim is made.") &&
                !m.TextSelection.Text.Contains("Index Terms"),"选整段到摘要末尾，排除关键词和邻栏");
            Drag(a,At(following.Glyphs[^1],.9));
            check(m.InlineSelection && !m.TextTools.IsVisible && m.RegionText.Text==multi,"跨行松手即入页边，不遮字");
            Adjust(b);
            Adjust(At(following.Glyphs[^1], .9));
            check(w.PaperTextKey(Key.Enter,ModifierKeys.Control),"Ctrl+Enter 翻译选文");
            Wait(()=>!w.Busy && m.Selected is { Saved:true, Target:"分类器" },"划选直接译到页边");
            check(model.Source==multi && model.Calls==2,"只提交选中字符一次");
            var exact = w.Snapshot().Annotations.Single(n => n.Quote == multi);
            check(exact.TextLines?.Count == 2 && m.Selected?.TextLines?.Count == 2 &&
                m.Boxes.Children.OfType<System.Windows.Shapes.Path>().Count() >= 2,
                "已保存选文按实际字行显示底色和下划线");
            ReadingWorkspaceChecks.Capture(w, "saved-text-mark");
            Drag(a,c);check(w.PaperTextKey(Key.E,ModifierKeys.None),"按 E 在页边配文");
            Wait(()=>!w.Busy && m.Comment.IsVisible && m.Comment.IsKeyboardFocused,"划选立即写笔记");
            m.Comment.Text="原文行笔记";Settle();
            check(w.Snapshot().Annotations.Any(n=>n.Comment=="原文行笔记" && n.Quote.StartsWith("Two classifiers")),
                "行笔记保留选文");
            m.Auto.IsChecked=true;
            var sx=(m.Paper.Width-2)/w.Snapshot().Layout.Pages[0].Width;
            Drag(new(309*sx,180*sx),new(565*sx,334*sx));
            Wait(()=>!w.Busy && m.PicturePreview.Source!=null && m.Comment.IsKeyboardFocused,"截图后就地配文");
            check(!w.Snapshot().Annotations.Any(n=>n.Label=="截图笔记"),"预览不留下空笔记");
            PictureViewerChecks.Open(m.PictureFrame);
            w.PictureDetail.Close();
            check(!w.Snapshot().Annotations.Any(n => n.Label == "截图笔记"), "大图看完直接返回不产生空笔记");
            PictureViewerChecks.Open(m.PictureFrame);
            PictureViewerChecks.Press(w.PictureDetail, Key.E);
            m.Comment.Text = "同样的准确率，不同的召回率。\n复核正例数。";
            Settle();
            check(w.PictureDetail.IsOpen && w.PictureDetail.MemoHost.Child == m.Comment &&
                w.Snapshot().Annotations.Count(n => n.Label == "截图笔记") == 1, "首次在大图下输入只保留一张图");
            w.PictureDetail.Close();
            Settle();
            var study=w.Snapshot();
            var picture=study.Annotations.Single(n=>n.Label=="截图笔记");
            var material=NotebookMaterial.Collect(study,Guid.NewGuid()).Single(n=>n.CropId==picture.Id);
            check(m.IsVisible && m.Comment.AcceptsReturn && picture.Comment==m.Comment.Text &&
                picture.Image.Length>400 && material.Image!.SequenceEqual(picture.Image) &&
                material.Body==picture.Comment && material.OriginPage==1 && material.OriginBounds==picture.Bounds,
                "留在页边，保留原图、位置和多行评论");
            check(model.Calls==2 && requests.Count==2,"勾选即译也不提交截图");
            m.Auto.IsChecked=false;
            ReadingWorkspaceChecks.Capture(w,"picture-note");
            m.Comment.Focus();
            m.Comment.Select(3, 3);
            var paperScale = m.Paper.Width;
            var paperOffset = m.Viewport.VerticalOffset;
            var detail = w.PictureDetail;
            PictureViewerChecks.Open(m.PictureFrame);
            check(detail.IsOpen && detail.Caption.Text.Contains("第 1 页"), "原图带页码");
            detail.ZoomAt(new(detail.Stage.ActualWidth * .65, detail.Stage.ActualHeight / 2), 2);
            Wait(() => detail.Viewport.Image.Width > 760, "缩略图换成笔记原始分辨率");
            check(detail.Viewport.Zoom == 2 && PictureViewerChecks.Press(detail, Key.Right) &&
                PictureViewerChecks.Press(detail, Key.PageDown), "异步换图保持放大倍数，方向键与翻页不穿透");
            ReadingWorkspaceChecks.Capture(w, "picture-detail-zoom");
            check(PictureViewerChecks.Press(detail, Key.Escape), "原图返回");
            Settle();
            check(!detail.IsOpen && m.Comment.IsKeyboardFocused && m.Comment.SelectionStart == 3 &&
                m.Comment.SelectionLength == 3 && m.Comment.Text == picture.Comment && m.CurrentPage == 1 &&
                Math.Abs(m.Paper.Width - paperScale) < 1 && Math.Abs(m.Viewport.VerticalOffset - paperOffset) < 1,
                "查看图片不丢输入焦点、插入点、原页比例或滚动位置");
            var editorHome = m.Comment.Parent;
            PictureViewerChecks.Inspect(w, m.PictureFrame, detail, Settle, check, "picture-detail");
            PictureViewerChecks.Open(m.PictureFrame);
            PictureViewerChecks.Press(detail, Key.E);
            Settle();
            check(m.Comment.Parent == detail.MemoHost && m.Comment.IsKeyboardFocused, "大图使用同一个输入框");
            m.Comment.CaretIndex = m.Comment.Text.Length;
            m.Comment.SelectedText = " 核对分母。";
            Settle();
            var caret = m.Comment.CaretIndex;
            PictureViewerChecks.Press(detail, Key.Escape);
            Settle();
            check(m.Comment.Parent == editorHome && m.Comment.IsKeyboardFocused && m.Comment.CaretIndex == caret &&
                w.Snapshot().Annotations.Single(n => n.Id == picture.Id).Comment.EndsWith("核对分母。"),
                "大图书写保留同一条批注、编辑位置和输入焦点");
            m.Comment.Undo();
            Settle();
            check(m.Comment.Text == picture.Comment && w.Snapshot().Annotations.Single(n => n.Id == picture.Id).Comment == picture.Comment,
                "返回后可撤销在大图下的修改");
            m.Comment.Redo();
            Settle();
            check(m.Comment.Text.EndsWith("核对分母。"), "原页可恢复已撤销的输入");
            PictureViewerChecks.Open(m.PictureFrame);
            detail.Close();
            Settle();
            check(!detail.IsOpen && detail.Artwork.Source == null && model.Calls == 2 &&
                w.Snapshot().Annotations.Count == study.Annotations.Count, "快速关闭不重开、不保存空笔记、不发图");
            m.SelectAt(new(95,265));Wait(()=>m.Selected?.Label=="摘要"&&!w.Busy,"已译摘要可直接回看");
            check(model.Calls==2,"回看已有摘要不重复送译");
            void CheckZoom()
            {
                double Width()=>m.Viewport.ViewportWidth;
                Point AtFraction(double x,double y)=>m.Paper.TranslatePoint(
                    new Point(m.Paper.ActualWidth*x,m.Paper.ActualHeight*y),m.Viewport);
                bool OutsidePaper()=>Canvas.GetLeft(m.SidePaper)>=Canvas.GetLeft(m.Paper)+m.Paper.Width-.1 &&
                    Canvas.GetLeft(m.LeftPaperLane)+m.LeftPaperLane.Width<=Canvas.GetLeft(m.Paper)+.1;
                var savedWidth=m.Paper.Width;
                m.ZoomTo("More");m.ZoomTo("More");m.ZoomTo("More");Settle();
                check(OutsidePaper() && Math.Abs(AtFraction(.5,0).X-Width()/2)<2,"160% 纸面居中且两侧不遮挡");
                m.Viewport.ScrollToVerticalOffset(m.PageTop+195);Settle();
                var pt=AtFraction(.68,.34);
                m.ZoomTo("More",pt);Settle();
                check((AtFraction(.68,.34)-pt).Length<2,"围绕右栏光标缩放");
                m.ZoomTo("Less",pt);Settle();
                check((AtFraction(.68,.34)-pt).Length<2,"光标缩放来回无漂移");
                for(int n=0;n<4;n++)m.ZoomTo("More");
                Settle();
                check(m.CurrentPage==1 && m.Viewport.ScrollableWidth>0 && OutsidePaper(),"放大至 240% 保留两端平移范围");
                m.ScrollAcross(10000);Settle();
                check(AtFraction(.99,.3).X<=Width() && OutsidePaper(),"右边缘完整可见");
                var place=m.CapturePosition()!;
                m.ScrollAcross(-10000);Settle();
                check(AtFraction(.01,.3).X>=0 && OutsidePaper(),"左边缘完整可见");
                m.RestorePosition(place);Settle();
                check(Math.Abs(m.CapturePosition()!.CenterX-place.CenterX)<.003,"恢复横向阅读位置");
                m.ZoomTo("Width");Settle();
                check(Math.Abs(m.Paper.Width-savedWidth)<1 && m.Viewport.HorizontalOffset<1,"适宽恢复并清除横向偏移");
                w.Width=880;w.Height=615;Settle();
                foreach(var side in new[]{0,1,2,3})
                {
                    m.LayoutMode.SelectedIndex=side;Settle();
                    for(int n=0;n<7;n++)m.ZoomTo("More");
                    Settle();
                    check(OutsidePaper() && m.Paper.Width>Width(),"窄窗放大可平移，布局 "+side);
                    m.ZoomTo("Page");Settle();
                    check(OutsidePaper() && m.Paper.Height<=m.Viewport.ViewportHeight+1,"整页复位，布局 "+side);
                    m.ZoomTo("Width"); Settle();
                }
                m.LayoutMode.SelectedIndex=0;w.Width=1390;w.Height=913;Settle();
                m.Viewport.ScrollToTop();Settle();
            }
            CheckZoom();
            void Seam(bool zoom)
            {
                if (zoom) {m.ZoomTo("More"); m.ZoomTo("More"); Settle(); m.Viewport.ScrollToHorizontalOffset(80); Settle();}
                Wait(()=>m.AfterImage.Source!=null,"第二页预读就绪");
                var x=m.Viewport.HorizontalOffset;
                var start=Canvas.GetTop(m.After);
                var height=m.Viewport.ViewportHeight;
                var preview=m.AfterImage.Source;
                m.Viewport.ScrollToVerticalOffset(start-height*.60);Settle();
                check(m.CurrentPage==1 && m.After.TranslatePoint(new Point(),m.Viewport).Y<height-50,"同屏可见两页");
                if(!zoom)ReadingWorkspaceChecks.Capture(w,"page-seam");
                var offset=start-height*.29;
                m.Viewport.ScrollToVerticalOffset(offset);Settle();
                check(m.CurrentPage==2 && ReferenceEquals(m.Original.Source,preview) && m.BeforeImage.Source!=null &&
                    Math.Abs(m.Viewport.VerticalOffset-offset)<2 && Math.Abs(x-m.Viewport.HorizontalOffset)<2,
                    $"跨页复用预读图并保留偏移，页 {m.CurrentPage} Y={m.Viewport.VerticalOffset}/{offset} X={m.Viewport.HorizontalOffset}/{x}");
                check(m.TextSelection==null && m.Selected==null,"连续滚动不擅自选择下一段");
                if(!zoom)ReadingWorkspaceChecks.Capture(w,"page-seam-next");
                m.Viewport.ScrollToVerticalOffset(start-height*.55);Settle();
                check(m.CurrentPage==1 && Math.Abs(m.Viewport.VerticalOffset-start+height*.55)<2,"上滚返回没有位置跳变");
            }
            Seam(false);Seam(true);
            check(model.Calls==2 && requests.Count==2,"翻页不触发额外请求");
            m.ZoomTo("Width");
            m.SelectAt(new(picture.Bounds.CenterX, picture.Bounds.CenterY));
            Wait(() => m.PicturePreview.Source != null && m.PicturePreview.IsVisible, "回到图片批注");
            PictureViewerChecks.Open(m.PictureFrame);
            PictureViewerChecks.Press(detail, Key.E);
            check(detail.MemoHost.Child == m.Comment, "编辑图片途中退出窗口");
        }
        finally
        {
            w.CloseForExit();
            pump();
            SynchronizationContext.SetSynchronizationContext(previous);
            check(!w.PictureDetail.IsOpen && w.PictureDetail.MemoHost.Child == null, "退出时释放大图、归还编辑器");
        }
    }
}
