using System.IO;
using LightTranslate.Core.Reading;

namespace LightTranslate.App;

// 自己编写的教学材料，不依赖账号与模型。只在随程序提供的论文、图注和引句均匹配时启用。
internal static class MethodExample
{
    internal static string PathName => Path.Combine(AppContext.BaseDirectory, "examples", "Method-example.pdf");
    internal sealed record Part(string Title, string Question, string Answer, string Quote, string Node);
    internal const string Overview = "先用两条路径把可能相关的段落找全，再对少量候选仔细排序。";
    internal const string Talk = "我会从图左边的问题开始。两条路径同时工作，分别看用词和语义。到了中间，我们把两个榜单按名次合并，因为原始分数没有统一尺度。最后，重排器只细读入围段落。它能改顺序，却救不回前面漏掉的候选。所以验证时要分开看覆盖率和排序质量。";
    internal const string Caution = "常数和名次只用于演示。要证明方法有效，还需要相同预算下的对照实验。";
    internal static readonly Part[] Parts =
    [
        new("为什么要检索两次", "同一个问题，为什么要交给两个索引？",
            "比如查找“漏检”。关键词检索容易找回含有原词的段落，语义检索有机会补上只写了“假阴性”的段落。两条路径并行，共享同一个问题。",
            "a single query is sent to both indexes at once", "Query"),
        new("两路并行召回", "两个分支分别擅长什么？",
            "上路查找相同的字词，下路比较表示之间的相似程度。每条路径各自产生一份有顺序的候选列表。箭头从同一处出发，其中一路无需等待另一路的结果。",
            "the dense index may return a passage about false negatives", "Dense index"),
        new("把两份排名合成一份", "两路分数的尺度不同，怎么合并？",
            "先按段落去重，再把名次换成可以相加的贡献值。示例中常数取 10。段落 A 只在一路排第一，得到 1/11。段落 B 在两路都排第二，得到 2/12，合并后 B 反而更靠前。",
            "Rank fusion combines ordinal positions instead of adding incomparable raw scores.", "Rank fusion"),
        new("重排候选段落", "融合后还要细读什么？",
            "重排器把问题和每条候选放在一起打分，输出最终顺序。融合决定哪些段落有机会进入精读，重排决定先展示哪一条。两路都漏掉的段落无法靠重排找回。",
            "The reranker reads the query together with each shortlisted passage.", "Reranker"),
        new("如何验证每一步", "怎样把召回收益和排序收益分开？",
            "在相同的候选数量上限下比较单路与双路的召回。然后固定同一份候选，比较重排前后的排序指标。这个教学例子提出了验证方案，没有报告实测增益。",
            "keep the fused shortlist fixed and compare the order before and after reranking", "")
    ];

    internal static MethodLesson? Read(MethodGuide guide)
    {
        if (guide.Figure?.Caption?.Text.Contains("Overview of the dual retrieval framework") != true) return null;
        var steps = new List<MethodStep>();
        foreach (var part in Parts)
        {
            var hit = guide.Sources.FirstOrDefault(s => s.Source.Contains(part.Quote, StringComparison.Ordinal));
            if (hit == null) return null;
            var label = guide.Labels.FirstOrDefault(l => l.Text == part.Node);
            steps.Add(new(part.Title, part.Question, part.Answer, hit, part.Quote, label));
        }
        return new(Overview, steps, Talk, Caution, Teaching: true);
    }
}
