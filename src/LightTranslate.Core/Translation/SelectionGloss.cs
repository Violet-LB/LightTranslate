using System.Text.RegularExpressions;
using LightTranslate.Core.Reading;

namespace LightTranslate.Core.Translation;

public sealed record Gloss(string Key, string Meaning, string Detail, string Kind);

/// <summary>使用本文显式定义和选区本身。不读取其他应用中未选择的段落。</summary>
public static class SelectionGloss
{
    private static readonly Regex Definition = new(
        @"(?<term>[a-zA-Z][a-zA-Z-]{1,32}(?:\s+[A-Za-z][A-Za-z-]{0,32}){1,8})\s*[(（](?<short>[A-Z][A-Z0-9]{1,9})[)）]",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Terms = new(@"[A-Za-z][A-Za-z0-9]{1,25}|[Α-Ωα-ω∇∂∑∫≈≠≤≥±∞∝∈∉∩∪⊂⊆⊥→⇒∀∃∏]",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Dictionary<string,(string Name,string Detail)> Known = new(StringComparer.Ordinal)
    {
        ["CI"] = ("置信区间", "confidence interval，注意置信水平与区间端点。"),
        ["SD"] = ("标准差", "standard deviation，描述观测值的离散程度。"),
        ["SE"] = ("标准误", "standard error，描述估计量的抽样波动。"),
        ["TP"] = ("真正例", "预测为正且实际为正。"), ["FP"] = ("假正例", "预测为正但实际为负。"),
        ["TN"] = ("真负例", "预测为负且实际为负。"), ["FN"] = ("假负例", "预测为负但实际为正。"),
        ["F1"] = ("F1 分数", "精确率与召回率的调和平均。注意平均方式。"),
        ["AUC"] = ("曲线下面积", "area under the curve，先确认对应 ROC 还是 PR 曲线。"),
        ["AUROC"] = ("ROC 曲线下面积", "横轴是假阳性率，纵轴是真阳性率。"),
        ["AUPRC"] = ("精确率与召回率曲线下面积", "分布变化会影响精确率，比较时留意正例比例。"),
        ["IoU"] = ("交并比", "交集面积与并集面积之比。"),
        ["MAE"] = ("平均绝对误差", "回归中指误差绝对值的平均数。也可能是模型名称。"),
        ["MSE"] = ("均方误差", "mean squared error，误差平方的平均数。"),
        ["RMSE"] = ("均方根误差", "均方误差的平方根。"),
        ["LLM"] = ("大语言模型", "large language model"),
        ["VLM"] = ("视觉语言模型", "vision-language model"),
        ["VQA"] = ("视觉问答", "visual question answering"),
        ["RAG"] = ("检索增强生成", "retrieval-augmented generation"),
        ["CNN"] = ("卷积神经网络", "convolutional neural network"),
        ["ViT"] = ("视觉 Transformer", "Vision Transformer"),
        ["MLP"] = ("多层感知机", "multilayer perceptron"),
        ["KL"] = ("KL 散度", "衡量概率分布的差异，方向不可互换。"),
        ["α"] = ("alpha，阿尔法", "常表示显著性水平或某个权重。"),
        ["β"] = ("beta，贝塔", "可能表示回归系数或第二类错误概率。"),
        ["γ"] = ("gamma，伽马", "常作为系数或折扣因子。"),
        ["Δ"] = ("大写 delta", "常表示差值或变化量。"),
        ["δ"] = ("delta，德尔塔", "常用作小量、偏差或增量。"),
        ["θ"] = ("theta，西塔", "在学习模型里常表示待估参数。"),
        ["λ"] = ("lambda，拉姆达", "可作正则项系数或特征值。"),
        ["μ"] = ("mu，缪", "可表示均值或前缀“微”。"),
        ["σ"] = ("sigma，西格玛", "可表示标准差或激活函数。"),
        ["π"] = ("pi，派", "可能表示圆周率或策略分布。"),
        ["τ"] = ("tau，陶", "可能表示阈值、温度或时间常数。"),
        ["ρ"] = ("rho，柔", "可能表示密度或相关系数。"),
        ["ε"] = ("epsilon，艾普西隆", "常表示误差、扰动或极小常数。"),
        ["Σ"] = ("大写 sigma", "可能表示协方差矩阵。求和算子通常写为 ∑。"),
        ["∇"] = ("梯度算子", "对标量函数求梯度。与向量点乘时可表示散度。"),
        ["∂"] = ("偏导数符号", "对某个变量求导，其余变量保持不变。"),
        ["∑"] = ("求和", "在指定下标范围内相加。"),
        ["∏"] = ("连乘", "在指定下标范围内相乘。"),
        ["∫"] = ("积分", "上下限给出积分区间。"),
        ["≈"] = ("近似等于", "两边近似相等。"), ["≠"] = ("不等于", "两边的值不同。"),
        ["≤"] = ("小于或等于", "包含相等的边界。"), ["≥"] = ("大于或等于", "包含相等的边界。"),
        ["±"] = ("正负", "报告数值时请核实后项是标准差、标准误还是其他量。"),
        ["∞"] = ("无穷大", "代表无界极限。"), ["∝"] = ("成正比", "两侧相差一个比例因子。"),
        ["∈"] = ("属于", "左边的元素在右边的集合内。"), ["∉"] = ("不属于", "左边的元素不在右边的集合内。"),
        ["∩"] = ("交集", "两个集合共有的元素。"), ["∪"] = ("并集", "属于任一集合的元素。"),
        ["⊆"] = ("子集", "左侧集合的所有元素都在右侧集合中。"),
        ["⊥"] = ("垂直或正交", "概率论中也可表示独立性。"),
        ["→"] = ("映射或趋近", "参照左右两边的量及上下文。"),
        ["⇒"] = ("推出", "左侧条件蕴含右侧结论。"), ["∀"] = ("对任意", "全称量词。"),
        ["∃"] = ("存在", "存在量词。")
    };

    public static bool IsSymbol(string s) => s.Length == 1 && Known.ContainsKey(s);

    public static Gloss? Lookup(string key, string context = "")
    {
        if (Known.TryGetValue(key, out var info))
            return new(key, info.Name, info.Detail, IsSymbol(key) ? "符号常用义" : "缩写常用义");
        if (context.Length > 0)
        {
            var word = key.ToLowerInvariant();
            if (word == "precision" && Regex.IsMatch(context, @"\b(float(ing)?|decimal|FP16|FP32|BF16|mixed|quantization)\b", RegexOptions.IgnoreCase))
                return new(key, "数值精度", "选区涉及浮点表示或量化。", "选区语境");
            if (word is "precision" or "accuracy" or "recall" &&
                Regex.IsMatch(context, @"\b(classifiers?|TP|FN|FP|positive|negative|classification|sensitivity|F1|AUROC)\b", RegexOptions.IgnoreCase))
                return new(key, word switch { "precision" => "精确率", "recall" => "召回率", _ => "准确率" },
                    word switch { "precision" => "TP / (TP + FP)", "recall" => "TP / (TP + FN)", _ => "预测正确的样本数 / 样本总数" }, "分类指标");
        }
        return null;
    }

    public static Gloss[] Extract(string raw, IReadOnlyList<GlossaryEntry>? personal = null)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 8000 || Selection.QuickSelection.IsSensitive(raw)) return [];
        var entries = new Dictionary<string, Gloss>(StringComparer.Ordinal);
        foreach (var term in (personal ?? []).Where(t => t.AppearsIn(raw)).Take(10))
            entries[term.Source] = new(term.Source, term.Target, "采用已指定的术语。", "个人术语");
        foreach (Match m in Definition.Matches(raw))
        {
            var key = m.Groups["short"].Value;
            var words = m.Groups["term"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < key.Length) continue;
            var tail = words.TakeLast(key.Length).ToArray();
            if (string.Concat(tail.Select(t => char.ToUpperInvariant(t[0]))) == key)
                entries.TryAdd(key, new(key, string.Join(" ", tail), "选区已给出完整写法。", "原文定义"));
        }
        foreach (Match m in Terms.Matches(raw))
        {
            if (entries.Count >= 12) break;
            if (!entries.ContainsKey(m.Value) && Lookup(m.Value, raw) is { } found)
                entries[m.Value] = found;
        }
        return entries.Values.Take(12).ToArray();
    }
}
