using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LightTranslate.App;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Documents;
using LightTranslate.Infrastructure.Reading;
using LightTranslate.Infrastructure.Translation;
using UglyToad.PdfPig;

internal static class PaperWordChecks
{
    internal static void Run(Action<bool,string> check,Action pump,Action<bool> theme)
    {
        var previous=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var model=new LocalOnlyTranslationService();
        var registry=new DocumentReaderRegistry();
        var copies=new List<string>();
        var opts=new TranslationServiceOptions();
        var services=new ReadingServices(new DocumentTranslator(registry.Readers,model,()=>opts),
            registry.PageRenderer,new DocumentExportService([new MarkdownDocumentExporter()]),
            new ReadingAssistant(model,()=>opts),()=>opts,()=>new(),()=>0,_=>{},LocalOnly:true,CopyText:copies.Add);
        var w=new ReadingWindow(services){Width=1280,Height=720,Left=-18100,Top=-18500,WindowStartupLocation=WindowStartupLocation.Manual,ShowInTaskbar=false};
        var m=w.Margins;
        void Flush(){pump();w.UpdateLayout();pump();}
        void Wait(Func<bool> ready)
        {
            var t=Stopwatch.StartNew();
            while (!ready() && t.Elapsed.TotalSeconds<30){pump();Thread.Sleep(6);}
            Flush();check(ready(),"加载文稿");
        }
        bool Reaches(FrameworkElement target,Point point)
        {
            var hit=w.InputHitTest(target.TranslatePoint(point,w));
            return hit is Visual element && (hit==target || target.IsAncestorOf(element));
        }
        try
        {
            w.Show();Flush();
            var files=Directory.GetFiles("external-tests","*.pdf").Order().ToArray();
            check(files.Length>0,"选择本机公开样本");
            foreach(var path in files)
            {
                theme(path.Contains("2206"));
                var t=w.OpenAsync(Path.GetFullPath(path));Wait(()=>t.IsCompleted);t.GetAwaiter().GetResult();
                if (!m.IsVisible)w.SetMargins(true);
                var layout=w.Snapshot().Layout;
                using var pdf=PdfDocument.Open(path);
                int candidates=0,hits=0,match=0,full=0,reach=0,attempted=0,dragOk=0,focused=0,tools=0;
                var times=new List<long>();
                for(int page=1;page<=pdf.NumberOfPages;page++)
                {
                    var sw=Stopwatch.StartNew();
                    if (page>1)w.MarginPage(page);
                    Wait(()=>m.IsVisible && m.CurrentPage==page&&m.Original.Source!=null);
                    times.Add(sw.ElapsedMilliseconds);
                    var raw=pdf.GetPage(page);
                    var rows=m.TextLayer.Rows;
                    var words=raw.GetWords().Where(q=>q.Text.Length>=4 && q.Text.All(char.IsAsciiLetter) &&
                        q.BoundingBox.Width>5 && q.BoundingBox.Height>3 && q.Letters.All(l=>l.TextOrientation==UglyToad.PdfPig.Content.TextOrientation.Horizontal)).ToArray();
                    if (words.Length==0)continue;
                    var eligible=words.Where(q=>q.Letters.Count==q.Text.Length).ToArray();
                    var fixedSize=page%2==0;
                    w.Width=fixedSize ? 880 : 1280; w.Height=fixedSize ? 570:720;Flush();
                    m.ZoomTo("Width");if (page%3==1){m.ZoomTo("More");m.ZoomTo("More");m.ZoomTo("More");}
                    Flush();
                    var sx=(m.Paper.Width-2)/raw.Width;var sy=(m.Paper.Height-2)/raw.Height;
                    check(m.CurrentPage==page && m.Original.Source!=null,$"连续缩放保持原页，目标 {page} 当前 {m.CurrentPage}");
                    var h0=hits;var m0=match;
                    var done=0;
                    foreach(var q in eligible)
                    {
                        var rect=q.BoundingBox;
                        var pos=new ScreenPoint((rect.Left+rect.Right)/2,raw.Height-(rect.Top+rect.Bottom)/2);
                        candidates++;
                        var word=m.TextLayer.WordAt(pos);
                        if(word==null)continue;
                        hits++;
                        if (word.Text==q.Text)match++;
                        else if(hits-match<12) Console.WriteLine($"boundary {page}: {q.Text[..Math.Min(q.Text.Length,15)]} -> {word.Text[..Math.Min(word.Text.Length,29)]}");
                        if(word.Text.Contains(q.Text,StringComparison.Ordinal))full++;
                        if(done>=4 || candidates%17!=3 || pos.X<38 || pos.X>raw.Width-38)continue;
                        var a=new Point((rect.Left+.06)*sx,pos.Y*sy);
                        var b=new Point((rect.Right-.06)*sx,pos.Y*sy);
                        m.Viewport.ScrollToVerticalOffset(m.PageTop+Math.Max(0,a.Y-m.Viewport.ViewportHeight*.45));
                        m.Viewport.ScrollToHorizontalOffset(Math.Max(0,a.X-raw.Width*sx*.18));
                        m.ClearTextSelection();Flush();
                        if(!Reaches(m.Overlay,a)||!Reaches(m.Overlay,b))continue;
                        reach++;
                        m.Viewport.Focus();
                        if((done&1)!=0)(a,b)=(b,a);
                        m.BeginGesture(a,false,false);m.ExtendGesture(b);m.EndGesture(b);Flush();
                        attempted++;
                        if (m.Viewport.IsKeyboardFocused)focused++;
                        if (m.TextTools.IsVisible && Reaches(m.CopyText,new(m.CopyText.ActualWidth/2,m.CopyText.ActualHeight/2)))tools++;
                        var n=copies.Count;w.PaperTextKey(Key.C,ModifierKeys.Control);
                        if (copies.Count==n+1&&copies[^1]==q.Text)dragOk++;
                        else if(attempted-dragOk<7)
                            Console.WriteLine($"miss page {page} len {q.Text.Length} got {m.TextSelection?.Text.Length} row {m.TextLayer.Hit(pos)?.Row}");
                        if (page==3&&done==2)ReadingWorkspaceChecks.Capture(w,"word-"+Path.GetFileNameWithoutExtension(path));
                        done++;
                    }
                    Console.WriteLine($"p{page} current={m.CurrentPage} eligible={eligible.Length} hits={hits-h0} exact={match-m0} done={done} lines={m.TextLayer.Rows.Count}");
                    m.ClearTextSelection();
                }
                Console.WriteLine($"{Path.GetFileName(path)} pages={pdf.NumberOfPages} candidates={candidates} hit={hits} exact={match} contains={full} gestures={attempted} matches={dragOk} toolbar={tools} focused={focused} medianPageMs={times.Order().ElementAt(times.Count/2)}");
                check(attempted==reach && attempted>0 && copies.Count>0,"选取实际单词");
            }
        }
        finally{ w.CloseForExit();pump();SynchronizationContext.SetSynchronizationContext(previous); }
    }
}
