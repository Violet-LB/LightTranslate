using System.IO;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;

internal static partial class MethodChecks
{
    private static void WithoutFigure(StudyLibrary library, Action<bool, string> check, Action pump)
    {
        var model = new Tutor();
        var w = Reader(library, model, () => new(), local: true);
        try
        {
            Show(w, pump);
            var document = ReadingSnapshot.FromText(
                "# 只含正文的实验设计\n\n现有检索方法难以同时覆盖术语和同义表达。\n\n" +
                "## 1 研究方法\n\n输入包含查询文本和一组预先切分的文章段落。\n\n" +
                "方法分为两个阶段。先检索候选，再把每个候选和问题一起打分。\n\n" +
                "最终输出是按相关性排序的前三个段落。\n\n## 2 验证\n\n" +
                "消融实验固定候选集合，只改变最后的排序过程，以检验排序的贡献。", "无图教学例");
            w.LoadSnapshot(document);
            pump();
            Click(w.MethodButton, pump);
            var g = w.Methods;
            Wait(() => g.Ready, pump);
            check(g.Guide?.Figure == null && g.Diagram.Artwork.Source != null && g.Guide?.Sources.Count >= 3 &&
                !g.Online.IsVisible && model.Calls == 0, "没有框架图的正文离线可用");
            g.Go(1);
            check(g.ActiveStep?.Quote.Contains("查询文本") == true && g.Diagram.Marked.IsVisible, "按实际输入段定位");
            pump();
            w.UpdateLayout();
            pump();
            ReadingWorkspaceChecks.Capture(w, "method-text-route");
            g.Memo.Text = "我会先确定候选是什么，再检查排序。";
            Click(g.Pen, pump);
            Ink(g.Ink, new(120, 88), new(156, 121), new(246, 58));
            Click(g.Ink.Done, pump);
            Click(g.Back, pump);
            var saved = library.List().Single(i => i.IsNotebook && i.Title.Contains(document.Layout.Title));
            var record = library.Load(saved.Id).Notebook!;
            check(record.Items.Any(i => i.Image is { Length: > 0 }) &&
                record.Items.Any(i => i.Ink != null && i.Body.Contains("候选是什么") && i.Quote.Contains("查询文本")),
                "片段笔记独立保存阅读路线和个人讲法");
        }
        finally { w.CloseForExit(); pump(); }
    }

    private static void Paper(StudyLibrary library, Action<bool, string> check, Action pump, string path)
    {
        var model = new Tutor();
        var w = Reader(library, model, () => new());
        try
        {
            Show(w, pump);
            var open = w.OpenAsync(Path.GetFullPath(path));
            Wait(() => open.IsCompleted && !w.Busy, pump, 45000);
            open.GetAwaiter().GetResult();
            Click(w.MethodButton, pump);
            var g = w.Methods;
            Wait(() => g.Ready, pump, 45000);
            var selected = g.Guide!.Figure;
            Console.WriteLine($"paper pages={w.Snapshot().Layout.PageCount} figures={g.Figures.Items.Count - 1} page={selected?.Page} labels={g.Guide.Labels.Count} steps={g.Lesson?.Steps.Count}");
            check(g.Guide.Sources.Count >= 4 && g.Diagram.Artwork.Source != null, "外部测试文档可本机导读");
            g.Go(2);
            pump();
            ReadingWorkspaceChecks.Capture(w, "paper-guide-" + Path.GetFileNameWithoutExtension(path));
            if (w.Snapshot().Layout.PageCount == 45)
            {
                check(selected?.Page == 2 && g.Guide.Sources.Any(s => s.Page == 3) &&
                    g.Guide.Sources.All(s => s.Page < 10), "评测图只取主文相关依据");
                g.Figures.SelectedIndex = 1;
                Wait(() => g.Ready && g.Guide?.Figure?.Page == 3, pump);
                check(g.Guide!.Sources.Any(s => s.Page == 7) && g.Guide.Labels.Any(l => l.Text.Contains("RBED")),
                    "缓解方法对应防御章节与图内模块");
                var rbed = g.Guide.Labels.First(l => l.Text == "RBED");
                check(g.Guide.Related(rbed).First().Page == 7, "点图中的缩写优先匹配第 7 页方法正文");
                g.SelectNode(rbed);
                pump();
                ReadingWorkspaceChecks.Capture(w, "paper-guide-second");
            }
            check(model.Calls == 0, "外部文档不会触发模型请求");
            Click(g.Back, pump);
        }
        finally { w.CloseForExit(); pump(); }
    }
}
