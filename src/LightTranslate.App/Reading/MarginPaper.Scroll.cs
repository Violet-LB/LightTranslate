using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using Image = System.Windows.Controls.Image;

namespace LightTranslate.App;

public partial class MarginPaper
{
    // 整篇共享一个滚动坐标系。只有当前页挂载可编辑的译注和选字层，前后页直接复用预读结果。
    private const double PageGap=16;
    private sealed record PageFrame(BitmapSource? Image,PdfTextLayer Text);
    private sealed record PageLoad(CancellationTokenSource Cancel, Task<PageFrame> Result, TaskCompletionSource? Requested);
    private readonly Dictionary<int,PageLoad> _frames=[];
    private readonly Dictionary<int,double> _extraHeights=[];
    private double[] _starts=[], _widths=[], _heights=[];
    private double _stripWidth, _fitHeight;
    private bool _following;
    internal bool FollowingScroll=>_following;
    internal double PageTop=>CurrentPage>0 && CurrentPage<=_starts.Length ? _starts[CurrentPage-1] : 0;
    private double LocalOffset=>Viewport.VerticalOffset-PageTop;

    private void ResetStrip()
    {
        foreach (var number in _frames.Keys.ToArray()) DropFrame(number);
        BeforeImage.Source=AfterImage.Source=null;
        BeforeLanes.Visibility=AfterLanes.Visibility=Before.Visibility=After.Visibility=Visibility.Collapsed;
        _starts=_widths=_heights=[];
        _extraHeights.Clear();
        _stripWidth=_fitHeight=0;
    }

    private void LayoutStrip(double available)
    {
        if (_book==null || CurrentPage<1 || CurrentPage>_book.PageCount) return;
        var width=_whole ? available : available*_scale;
        var fit=_whole ? Math.Max(150,Viewport.ActualHeight-37) : 0;
        var n=_book.PageCount;
        if (_stripWidth!=width || _fitHeight!=fit || _starts.Length!=n)
        {
            var keep=_starts.Length==n && !_following && !_zooming;
            var oldTop=PageTop;
            var fraction=keep ? LocalOffset/Math.Max(1,_heights[CurrentPage-1]) : 0;
            _stripWidth=width;
            _fitHeight=fit;
            _starts=new double[n]; _widths=new double[n]; _heights=new double[n];
            _extraHeights.Clear();
            for(var i=0;i<n;i++)
            {
                var page=_book.Pages[i];
                var ratio=page.Width>0 && page.Height>0 ? page.Height/page.Width : 1;
                var paper=fit>0 ? Math.Min(width,fit/ratio) : width;
                _widths[i]=paper+2;
                _heights[i]=paper*ratio+2;
            }
            MeasureStrip();
            if (keep && Math.Abs(PageTop-oldTop)>.5)
                Viewport.ScrollToVerticalOffset(PageTop+fraction*Paper.Height);
        }
        Strip.Width=Sheet.Width;
        Place(Sheet,0,PageTop);
        PlaceNeighbor(Before,BeforeImage,CurrentPage-1);
        PlaceNeighbor(After,AfterImage,CurrentPage+1);
    }

    private void MeasureStrip()
    {
        double y=0;
        for(var i=0;i<_starts.Length;i++)
        {
            _starts[i]=y;
            y+=_heights[i]+_extraHeights.GetValueOrDefault(i+1)+PageGap;
        }
        Strip.Height=Math.Max(0,y-PageGap);
    }

    private void UpdatePageExtent(double height)
    {
        if(CurrentPage<1 || CurrentPage>_starts.Length) return;
        var extra=Math.Max(0,height-Paper.Height);
        if(Math.Abs(_extraHeights.GetValueOrDefault(CurrentPage)-extra)<.5) return;
        _extraHeights[CurrentPage]=extra;
        MeasureStrip();
        if(CurrentPage<_starts.Length)
        {
            Canvas.SetTop(After,_starts[CurrentPage]);
            Canvas.SetTop(AfterLanes,_starts[CurrentPage]);
        }
    }

    private void PlaceNeighbor(Border border,Image image,int number)
    {
        var i=number-1;
        var lanes=border==Before ? BeforeLanes : AfterLanes;
        lanes.Visibility=border.Visibility=Show((uint)i<_starts.Length);
        if (!border.IsVisible) {image.Source=null;return;}
        border.Width=_widths[i]; border.Height=_heights[i];
        lanes.Width=Sheet.Width;
        lanes.Height=border.Height+_extraHeights.GetValueOrDefault(number);
        Place(lanes,0,_starts[i]);
        Place(border,_leftWidth+(Paper.Width-border.Width)/2,_starts[i]);
        image.Source=_frames.TryGetValue(number,out var frame) && frame.Result.IsCompletedSuccessfully
            ? frame.Result.Result.Image : null;
    }

    internal void ScrollToCurrent()
    {
        _positionRevision++;
        Viewport.ScrollToVerticalOffset(PageTop);
    }

    private void FollowScroll()
    {
        if (!IsVisible || _press || _following || _moving!=null || _starts.Length<2 ||
            Viewport.ViewportHeight<=0 || CurrentPage<1) return;
        var line=Viewport.VerticalOffset+Math.Min(Viewport.ViewportHeight*.42,_heights[CurrentPage-1]*.65);
        var index=Array.BinarySearch(_starts,line);
        if (index<0) index=Math.Max(0,~index-1);
        if (Viewport.VerticalOffset<1) index=0;
        else if (Viewport.VerticalOffset>=Viewport.ScrollableHeight-1) index=_starts.Length-1;
        if (index+1==CurrentPage) return;
        FollowPage(index+1);
        if (_busy && CurrentPage!=index+1)
        {
            // 正在保存圈选时不切换提交对象，也不允许滚入尚未挂载的空白页面。
            var first=CurrentPage>1 ? _starts[CurrentPage-2] : 0;
            var last=CurrentPage+1<_starts.Length ? _starts[CurrentPage+1]-Viewport.ViewportHeight : Viewport.ScrollableHeight;
            var y=Math.Clamp(Viewport.VerticalOffset,first,Math.Max(first,last));
            if (Math.Abs(y-Viewport.VerticalOffset)>1) Viewport.ScrollToVerticalOffset(y);
        }
    }

    private void FollowPage(int number)
    {
        _following=true;
        try { PageRequested?.Invoke(number); }
        finally { _following=false; }
    }

    private void AdjacentPressed(object sender,MouseButtonEventArgs e)
    {
        if (_busy || _press) return;
        var page=CurrentPage+(sender==Before ? -1 : 1);
        FollowPage(page);
        if (CurrentPage!=page || Original.Source==null) return;
        // 已露出的邻页可直接点击或起笔，第一次按下也传给新的文字层。
        Viewport.UpdateLayout();
        Begin(Overlay,e);
    }

    private void DropFrame(int number)
    {
        if (!_frames.Remove(number,out var load)) return;
        load.Cancel.Cancel();
        load.Cancel.Dispose();
    }

    private PageLoad Frame(DocumentPageInfo page,bool prefetch)
    {
        if (_frames.TryGetValue(page.PageNumber, out var cached))
        {
            // 快速滚入预读页时，立即接管同一个任务，不用再等预读延迟。
            if (!prefetch) cached.Requested?.TrySetResult();
            return cached;
        }
        var book=_book!;
        var renderer=_renderer!;
        var cancel=new CancellationTokenSource();
        var token=cancel.Token;
        var requested = prefetch ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) : null;
        async Task<PageFrame> Render()
        {
            if (requested != null)
                await Task.WhenAny(requested.Task, Task.Delay(90, token));
            else
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            token.ThrowIfCancellationRequested();
            var scale=Math.Clamp(3200/Math.Max(page.Width,page.Height),.25,3.35);
            var text=Task.Run(()=>
            {
                try { return Infrastructure.Documents.PdfLayoutExtractor.ReadPageText(book,page,token); }
                catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
                { return PdfTextLayer.Empty; }
            },token);
            var image=Task.Run(()=>
            {
                if (renderer is Infrastructure.Documents.PdfPageRenderer pdf)
                    return pdf.RenderForReading(book.SourcePath, page.PageNumber, scale, token);
                var bitmap=renderer.RenderPage(book.SourcePath,DocumentKind.Pdf,page.PageNumber,scale);
                token.ThrowIfCancellationRequested();
                return DocumentPageView.CreateBitmap(bitmap);
            },token);
            await Task.WhenAll(text,image);
            return new(await image,await text);
        }
        return _frames[page.PageNumber] = new(cancel, Render(), requested);
    }

    private async Task PreloadAsync(int number)
    {
        if (_book==null || number<1 || number>_book.PageCount) return;
        var load=Frame(_book.Pages[number-1],true);
        try
        {
            var frame=await load.Result;
            if (_frames.GetValueOrDefault(number)!=load) return;
            if (number==CurrentPage+1) AfterImage.Source=frame.Image;
            if (number==CurrentPage-1) BeforeImage.Source=frame.Image;
        }
        catch(Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_frames.GetValueOrDefault(number)==load && number!=CurrentPage) DropFrame(number);
        }
    }

    private async Task LoadPageAsync(DocumentPageInfo page)
    {
        var number=page.PageNumber;
        foreach (var key in _frames.Keys.Where(k=>Math.Abs(k-number)>1).ToArray()) DropFrame(key);
        var load=Frame(page,false);
        Loading.Text = "";
        try
        {
            if (!load.Result.IsCompleted)
            {
                await Task.WhenAny(load.Result, Task.Delay(180));
                if (_frames.GetValueOrDefault(number) == load && CurrentPage == number && !load.Result.IsCompleted)
                    Loading.Text = "载入 PDF 原页…";
            }
            var frame=await load.Result;
            if (_frames.GetValueOrDefault(number)!=load || CurrentPage!=number) return;
            Original.Source=frame.Image;
            ActivateTextLayer(frame.Text);
            Loading.Text=Original.Source==null ? "原页无法显示。可切回段落阅读。" : "";
            Fit();
            _=PreloadAsync(number+1);
            _=PreloadAsync(number-1);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_frames.GetValueOrDefault(number)!=load || CurrentPage!=number) return;
            DropFrame(number);
            Loading.Text="无法载入原页，请检查 PDF 原件。";
        }
    }
}
