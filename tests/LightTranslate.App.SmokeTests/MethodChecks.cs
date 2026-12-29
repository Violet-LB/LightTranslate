using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Threading;
using LightTranslate.App;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;

internal static partial class MethodChecks
{
    private static readonly string Output = Path.GetFullPath("artifacts/reading-qa/v2");

    internal static void Run(Action<bool, string> check, Action pump, Action<bool> theme)
    {
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        Directory.CreateDirectory(Output);
        var library = new StudyLibrary(Path.Combine(Output, "method-test-" + Guid.NewGuid().ToString("N")));
        try
        {
            theme(false);
            Handwriting(library, check, pump);
            Guide(library, check, pump, theme);
            WithoutFigure(library, check, pump);
            Embedded(check, pump);
            if (Environment.GetEnvironmentVariable("LIGHTTRANSLATE_GUIDE_TEST_PATH") is { Length: > 0 } path)
                Paper(library, check, pump, path);
        }
        finally
        {
            theme(false);
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }

    private static void Show(Window window, Action pump)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = window.Top = -22000;
        window.ShowInTaskbar = false;
        window.Show();
        window.UpdateLayout();
        pump();
    }

    private static void Wait(Func<bool> ready, Action pump, int milliseconds = 15000)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!ready() && watch.ElapsedMilliseconds < milliseconds)
        {
            pump();
            Thread.Sleep(8);
        }
        pump();
        if (!ready()) throw new InvalidOperationException("方法导读窗口等待超时");
    }

    private static void Click(Button target, Action pump)
    {
        if (!target.IsVisible || !target.IsEnabled) throw new InvalidOperationException("操作不可用 " + target.Name);
        target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        pump();
    }

    private static void Ink(HandwritingPad pad, params Point[] points)
    {
        var stroke = new Stroke(new StylusPointCollection(points), pad.Paper.DefaultDrawingAttributes.Clone());
        pad.Paper.Strokes.Add(stroke);
    }

    private static void Handwriting(StudyLibrary library, Action<bool, string> check, Action pump)
    {
        var item = new NoteItem { Kind = NoteElement.Figure, Title = "推导", Body = "手写与文字同时保留。",
            Image = File.ReadAllBytes("tests/assets/ocr-test.png") };
        var window = new NotebookWindow(library, new("手写测试", [item]), create: true);
        var id = Guid.Empty;
        try
        {
            Show(window, pump);
            Click(window.Handwrite, pump);
            var pad = window.DrawingPad;
            check(pad.IsOpen && pad.Paper.IsVisible, "笔记编辑器打开手写纸");
            Ink(pad, new(110, 95), new(115, 155), new(118, 220));
            pad.Red.IsChecked = true;
            Ink(pad, new(124, 153), new(230, 152), new(280, 151));
            Click(pad.Undo, pump);
            check(pad.Paper.Strokes.Count == 1, "按笔画撤销");
            Click(pad.Redo, pump);
            check(pad.Paper.Strokes.Count == 2 && pad.Paper.Strokes[1].DrawingAttributes.Color.R > 150, "笔色与笔画均恢复");
            Click(pad.Done, pump);
            check(window.Current?.Ink is { Strokes.Length: > 0, Preview.Length: > 90 } &&
                window.InkThumbnail.Source != null, "写完后笔迹与通用图片同时保留");
            var save = window.SaveAsync(true);
            Wait(() => save.IsCompleted, pump);
            check(save.GetAwaiter().GetResult(), "手写笔记独立保存");
            id = window.Entry!.Id;
        }
        finally { window.CloseForExit(); pump(); }
        var loaded = library.Load(id).Notebook!;
        var entry = library.List().Single(e => e.Id == id);
        var reopened = new NotebookWindow(library, loaded, entry);
        try
        {
            Show(reopened, pump);
            Click(reopened.Handwrite, pump);
            check(reopened.DrawingPad.Paper.Strokes.Count == 2, "离开原文重新打开笔记，保留可编辑笔画");
            Ink(reopened.DrawingPad, new(190, 200), new(215, 232), new(270, 166));
            Click(reopened.DrawingPad.Done, pump);
            check(reopened.Current?.Body == item.Body && reopened.Current.Image!.SequenceEqual(item.Image),
                "修改手写内容不影响原图和文字");
            var path = Path.Combine(Output, "ink-test.feishu.docx");
            var export = NotebookExport.WriteResearchAsync(path, reopened.Book, true, default);
            Wait(() => export.IsCompleted, pump);
            export.GetAwaiter().GetResult();
            using var zip = ZipFile.OpenRead(path);
            check(zip.Entries.Count(e => e.FullName.StartsWith("word/media/")) >= 2, "飞书稿包含原图与手写图");
            using var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open());
            check(reader.ReadToEnd().Contains(item.Body), "飞书正文可以编辑");
        }
        finally { reopened.CloseForExit(); pump(); }
    }
}
