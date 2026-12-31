using System.Text;
using LightTranslate.Core.Documents;

namespace LightTranslate.Core.Reading;

public enum ReadingPaper { System, White, Warm, Night }

public sealed record ReadingAppearance(
    ReadingPaper Paper = ReadingPaper.System, bool SansSerif = false, int Spacing = 0, bool Narrow = false)
{
    public bool Parallel { get; init; }
    public bool PdfMargins { get; init; }
    public MarginSides MarginSides { get; init; }
    public Guid? ActiveMargin { get; init; }
    public PdfReadingPosition? PdfPosition { get; init; }
}

// 仅保存页码与视口几何，不包含选中文字和外发开关。旧存档没有此字段。
public sealed record PdfReadingPosition(int Page, double Scale, bool Whole, double CenterX, double ReadingY);

/// <summary>跨论文对读只携带选中的段落和相对来源，不复制文件路径、整篇论文、图片或私人笔记。</summary>
public sealed record ReadingEvidence(string Title, string FileName, string BlockId, int Paragraph,
    int PdfPage, string Original, string Translation, bool Revised)
{
    public string Location => PdfPage > 0 ? $"第 {PdfPage} 页 · 段 {Paragraph}" : $"第 {Paragraph} 段";
}

public sealed record ReadingNote(string BlockId, string Category, string Comment, string Analysis = "")
{
    public static IReadOnlyList<string> Categories { get; } = ["要点", "方法", "证据", "局限", "疑问"];
    public string Excerpt { get; init; } = "";
    public string Origin { get; init; } = "";
    public string RelatedBlockId { get; init; } = "";
    public ReadingEvidence? OtherPaper { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MarginMarkup? Markup { get; init; }
}

/// <summary>与新段落不能一一对应的旧内容，独立保留供人工核对。不会进入新译文或模型请求。</summary>
public sealed record PreviousPassage(int Page, string Id, string Source, string Translation,
    ReadingNote? Note, string Draft, bool Revised, bool Flagged)
{
    public string Label => $"第 {Page} 页　{(Note != null ? "笔记" : Draft.Length > 0 ? "修订" : Translation.Length>0 ? "旧译" : "标记")}";
    public string Sample => ReadingGuide.Snippet(Source,length:70);
}

/// <summary>研读快照用于手动存档和可暂停的本机加密库。包括主动截取的选区，无模型凭据或内嵌 PDF。</summary>
public sealed record ReadingSnapshot
{
    public int Version { get; init; } = 1;
    public required DocumentLayout Layout { get; init; }
    public string SourceDigest { get; init; } = "";
    public string CurrentBlockId { get; init; } = "";
    public IReadOnlyDictionary<string,bool> LeftMargins { get; init; } = new Dictionary<string,bool>();
    public IReadOnlyList<string> ExpandedMargins { get; init; } = [];
    public IReadOnlyDictionary<string,double> MarginPositions { get; init; } = new Dictionary<string,double>();
    public string PinnedBlockId { get; init; } = "";
    public string ViewportBlockId { get; init; } = "";
    public double ViewportFraction { get; init; }
    public IReadOnlyList<PreviousPassage> Previous { get; init; } = [];
    public IReadOnlyList<ReadingNote> Notes { get; init; } = [];
    public IReadOnlyList<PageAnnotation> Annotations { get; init; } = [];
    public IReadOnlyList<GlossaryEntry> Glossary { get; init; } = [];
    public IReadOnlyList<string> Revised { get; init; } = [];
    public IReadOnlyList<string> Flagged { get; init; } = [];
    public double Scale { get; init; } = 1;
    public DocumentViewMode Mode { get; init; } = DocumentViewMode.SideBySide;
    public bool IsExample { get; init; }
    public ReadingAppearance Appearance { get; init; } = new();

    public static ReadingSnapshot FromText(string text, string title, string? translation = null,
        Translation.TranslationDirection direction = Translation.TranslationDirection.EnglishToChinese)
    {
        var layout = MarkdownDocumentParser.Parse(text, "", Encoding.UTF8.GetByteCount(text));
        if (!string.IsNullOrWhiteSpace(translation))
        {
            // 划词卡已完成的翻译对应整段选区。保留选区段落边界，不按行猜测对齐关系。
            var block = new DocumentBlock
            {
                Id = "p1-b0", PageNumber = 1, Rect = layout.Pages[0].MediaBox,
                Kind = DocumentBlockKind.Body, Text = text, Translation = translation,
                Status = DocumentBlockStatus.Done, Direction = direction,
                SourceHash = DocumentBlock.ComputeSourceHash(text, DocumentBlockKind.Body, 0)
            };
            layout = layout with { Blocks = [block] };
        }

        if (direction == Translation.TranslationDirection.ChineseToEnglish)
            layout = layout with { Blocks = layout.Blocks.Select(b => b with { Direction = direction }).ToArray() };
        return new ReadingSnapshot
        {
            Layout = layout with { Title = layout.Title.Length > 0 ? layout.Title : title }
        };
    }

    public static ReadingSnapshot Example()
    {
        // 人工编写的课堂算例，无真实研究数据、模型调用或隐式文件写入。
        const string source = """
            # When Accuracy Hides the Errors

            ## 1  A small example

            Consider a toy dataset with 100 samples. Only 10 belong to the positive class. A classifier that always predicts the negative class gets 90% accuracy (Table 1).

            Accuracy alone cannot tell us which class was missed. In this example, the classifier fails to identify every positive sample.

            ## 2  Look at the denominator

            Recall is the fraction of actual positives that the model detects. Its denominator counts true positives (TP) and false negatives (FN). Here, all ten positives are missed, so recall is zero.

            $$\mathrm{Recall} = \frac{TP}{TP + FN} = \frac{0}{0+10} = 0$$

            | Prediction | Positive | Negative |
            |---|---|---|
            | Positive | 0 | 0 |
            | Negative | 10 | 90 |

            Table 1. Confusion matrix for the toy classifier. Columns represent the true class.

            ## 3  Compare two classifiers

            A second classifier finds 8 positives and incorrectly flags 8 negatives. It has the same accuracy of 90%, but its recall rises to 80%.

            ## 4  Limitations

            These toy counts illustrate the effect of class imbalance. They do not describe a real experiment and cannot establish which classifier is preferable without specifying the cost of each error.
            """;
        string?[] translations =
        [
            "准确率掩盖了哪些错误？",
            "一个简单的例子",
            "假设有一组包含 100 个样本的模拟数据，其中只有 10 个正例。即使分类器始终把样本判为负例，准确率也能达到 90%（表 1）。",
            "仅凭准确率，我们无法判断模型漏掉了哪一类。在这个例子里，分类器漏掉了全部正例。",
            "看清分母",
            "召回率衡量的是实际正例中有多少被模型识别出来。分母为真正例（TP）与假负例（FN）之和。这里的十个正例全部漏检，因此召回率为零。",
            null, null,
            "表 1. 示例分类器的混淆矩阵。各列表示真实类别。",
            "比较两个分类器",
            "第二个分类器找到了 8 个正例，同时将 8 个负例误判为正例。它的准确率同样为 90%，召回率却提高到了 80%。",
            "局限",
            "这些模拟计数用来说明类别不平衡的影响。它们不代表真实实验。要判断哪一个分类器更合适，还需要明确每类错误的代价。"
        ];
        var demo = FromText(source, "本地示例");
        var blocks = demo.Layout.Blocks.Select((block, i) =>
            translations[i] is { } translated
                ? block with
                {
                    Translation = block.Style.Level == 2 ? $"{block.Text[0]}  {translated}" : translated,
                    Status = DocumentBlockStatus.Done
                }
                : block).ToArray();
        return demo with
        {
            IsExample = true,
            Layout = demo.Layout with { Blocks = blocks },
            CurrentBlockId = blocks[2].Id,
            Glossary = [new("accuracy", "准确率"), new("recall", "召回率")],
            Notes = [new(blocks[10].Id, "证据", "比较两个分类器时，同时报告准确率和召回率。")]
        };
    }
}
