using System.Text;
using System.Text.RegularExpressions;
using LightTranslate.Core.Reading;

namespace LightTranslate.Core.Translation;

public enum TranslationDomain { Auto, Academic, ComputerScience, Medical, Everyday }

/// <summary>只根据当前文本和显式标题判定领域。领域提示与个人术语按实际命中追加。</summary>
public static class TranslationExpertise
{
    private static readonly Regex Medical = Pattern(
        @"\b(patients?|cohorts?|clinical|diagnos(is|tic)|radiograph\w*|biopsy|pulmonary|cardiac|echocardiogra\w+|oncology|pathology|endpoints?|adverse events?|medications?|placebo|hospital|randomi[sz]ed controlled|morbidity|incidence|mortality|survival|hazard ratio|odds ratio|ECG|EHR|MRI|ICU|mmHg)\b|患者|队列|临床|诊断|影像|超声|心电图|病理|病灶|阴性|阳性|疾病|生存率|入院|不良事件|疗效");
    private static readonly Regex Computing = Pattern(
        @"\b(transformers?|classifiers?|tokens?|neural|convolution\w*|embedding\w*|logits?|datasets?|training|pretrain\w*|attention|fine-tun\w*|large language models?|machine learning|ablation|overfitting|backpropagation|GPU|LLMs?|VQA|AUROC|AUPRC|APIs?|compiler|runtime|inference|latency)\b|分类器|模型训练|神经网络|语言模型|大模型|推理|预训练|注意力|词元|微调|数据集|消融|过拟合|梯度|编译器|算法");
    private static readonly Regex Academic = Pattern(
        @"\b(abstract|equations?|experiments?|hypothesis|confidence intervals?|significan\w+|correlat\w+|estimat\w+|theorem|evidence|methodology|limitations?|results?|variance|statistical|figures?|tables?|benchmark\w*|compared with|outperform\w*)\b|\[\d+\]|\b[pnr]\s*[<=>≤≥]\s*\d|文献|研究|实验|统计|摘要|效应|显著|置信区间|对照组|方法|结论|如图|如表");
    private static readonly Regex Dialogue = Pattern(
        @"\b(hi|hello|please|thanks|sorry|tomorrow|meeting|schedule|weekend|email|could you|would you|can you|let's|looking forward|best regards)\b|你好|谢谢|能否|麻烦|明天|今天|开会|邮件|周末|请问|帮我|期待");

    private static Regex Pattern(string pattern) => new(pattern,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string Name(TranslationDomain domain) => domain switch
    {
        TranslationDomain.Medical => "医学与临床",
        TranslationDomain.ComputerScience => "计算机与 AI",
        TranslationDomain.Academic => "学术通用",
        TranslationDomain.Everyday => "日常沟通",
        _ => "智能匹配"
    };

    public static TranslationDomain Resolve(string text, TranslationDomain preference,
        bool document = false)
    {
        if (preference is not TranslationDomain.Auto && Enum.IsDefined(preference)) return preference;
        if (Medical.IsMatch(text)) return TranslationDomain.Medical;
        if (Computing.IsMatch(text)) return TranslationDomain.ComputerScience;
        if (Academic.IsMatch(text)) return TranslationDomain.Academic;
        if (!document && Dialogue.IsMatch(text)) return TranslationDomain.Everyday;
        return document ? TranslationDomain.Academic : TranslationDomain.Auto;
    }

    // 以完整短语为主。可能多义的短词只在命中领域且上下文明确时作为候选。
    private static readonly (TranslationDomain Domain, string English, string Chinese)[] Terms =
    [
        (TranslationDomain.Academic, "confidence interval", "置信区间"),
        (TranslationDomain.Academic, "confidence intervals", "置信区间"),
        (TranslationDomain.Academic, "credible interval", "可信区间"),
        (TranslationDomain.Academic, "standard deviation", "标准差"),
        (TranslationDomain.Academic, "standard error", "标准误"),
        (TranslationDomain.Academic, "statistical power", "统计功效"),
        (TranslationDomain.Academic, "effect size", "效应量"),
        (TranslationDomain.Academic, "point estimate", "点估计"),
        (TranslationDomain.Academic, "percentage points", "个百分点"),
        (TranslationDomain.Academic, "percentage point", "个百分点"),
        (TranslationDomain.Academic, "sensitivity analysis", "敏感性分析"),
        (TranslationDomain.Academic, "confounding factors", "混杂因素"),
        (TranslationDomain.Academic, "external validation", "外部验证"),
        (TranslationDomain.Academic, "out-of-sample", "样本外"),
        (TranslationDomain.Academic, "ground truth", "参考真值"),
        (TranslationDomain.Academic, "cross-validation", "交叉验证"),
        (TranslationDomain.Academic, "Bayesian inference", "贝叶斯推断"),
        (TranslationDomain.Academic, "null hypothesis", "原假设"),
        (TranslationDomain.Academic, "multiple comparisons", "多重比较"),
        (TranslationDomain.Academic, "bootstrap resampling", "自助法重采样"),
        (TranslationDomain.Medical, "hazard ratio", "风险比"),
        (TranslationDomain.Medical, "odds ratio", "比值比"),
        (TranslationDomain.Medical, "relative risk", "相对风险"),
        (TranslationDomain.Medical, "positive predictive value", "阳性预测值"),
        (TranslationDomain.Medical, "negative predictive value", "阴性预测值"),
        (TranslationDomain.Medical, "diagnostic sensitivity", "诊断灵敏度"),
        (TranslationDomain.Medical, "diagnostic specificity", "诊断特异度"),
        (TranslationDomain.Medical, "retrospective cohort", "回顾性队列"),
        (TranslationDomain.Medical, "randomized controlled trial", "随机对照试验"),
        (TranslationDomain.Medical, "intention-to-treat", "意向性治疗"),
        (TranslationDomain.Medical, "primary endpoint", "主要终点"),
        (TranslationDomain.Medical, "adverse event", "不良事件"),
        (TranslationDomain.Medical, "adverse events", "不良事件"),
        (TranslationDomain.Medical, "patient-level", "患者层面"),
        (TranslationDomain.Medical, "electronic health records", "电子健康记录"),
        (TranslationDomain.Medical, "chest radiograph", "胸部 X 线片"),
        (TranslationDomain.Medical, "chest radiographs", "胸部 X 线片"),
        (TranslationDomain.Medical, "pulmonary hypertension", "肺动脉高压"),
        (TranslationDomain.Medical, "pulmonary arterial hypertension", "动脉性肺动脉高压"),
        (TranslationDomain.Medical, "pleural effusion", "胸腔积液"),
        (TranslationDomain.Medical, "ejection fraction", "射血分数"),
        (TranslationDomain.ComputerScience, "precision", "精确率"),
        (TranslationDomain.ComputerScience, "recall", "召回率"),
        (TranslationDomain.ComputerScience, "accuracy", "准确率"),
        (TranslationDomain.ComputerScience, "false positive rate", "假阳性率"),
        (TranslationDomain.ComputerScience, "false negative rate", "假阴性率"),
        (TranslationDomain.ComputerScience, "confusion matrix", "混淆矩阵"),
        (TranslationDomain.ComputerScience, "ablation study", "消融实验"),
        (TranslationDomain.ComputerScience, "ablation studies", "消融实验"),
        (TranslationDomain.ComputerScience, "self-attention", "自注意力"),
        (TranslationDomain.ComputerScience, "cross-attention", "交叉注意力"),
        (TranslationDomain.ComputerScience, "chain of thought", "思维链"),
        (TranslationDomain.ComputerScience, "chain-of-thought", "思维链"),
        (TranslationDomain.ComputerScience, "in-context learning", "上下文学习"),
        (TranslationDomain.ComputerScience, "contrastive learning", "对比学习"),
        (TranslationDomain.ComputerScience, "representation learning", "表征学习"),
        (TranslationDomain.ComputerScience, "retrieval-augmented generation", "检索增强生成"),
        (TranslationDomain.ComputerScience, "out-of-distribution", "分布外"),
        (TranslationDomain.ComputerScience, "large language model", "大语言模型"),
        (TranslationDomain.ComputerScience, "vision-language model", "视觉语言模型"),
        (TranslationDomain.ComputerScience, "visual question answering", "视觉问答"),
        (TranslationDomain.ComputerScience, "data leakage", "数据泄漏"),
        (TranslationDomain.ComputerScience, "class imbalance", "类别不平衡"),
        (TranslationDomain.ComputerScience, "calibration error", "校准误差"),
        (TranslationDomain.ComputerScience, "fine-tuning", "微调"),
        (TranslationDomain.ComputerScience, "overfitting", "过拟合"),
        (TranslationDomain.ComputerScience, "inference latency", "推理延迟"),
        (TranslationDomain.ComputerScience, "knowledge distillation", "知识蒸馏"),
        (TranslationDomain.ComputerScience, "attention mechanism", "注意力机制"),
        (TranslationDomain.ComputerScience, "loss function", "损失函数")
    ];

    public static int TermCount => Terms.Length;

    public static WordDefinition? LocalMeaning(string term, TranslationDomain domain)
    {
        if (domain == TranslationDomain.Everyday) return null;
        var match = Terms.FirstOrDefault(item => item.English.Equals(term, StringComparison.OrdinalIgnoreCase) &&
            (item.English.Contains(' ') || item.English.Contains('-') || domain == item.Domain));
        return match.English is null ? null : new WordDefinition(term, "",
            [new WordSense(Name(match.Domain), [match.Chinese])]);
    }

    public static string Guidance(string text, TranslationDomain preference, TranslationDirection direction,
        IReadOnlyList<GlossaryEntry>? personal = null, bool document = false, string context = "")
    {
        var domain = Resolve(context + " " + text, preference, document);
        var instruction = domain switch
        {
            TranslationDomain.Medical =>
                "医学文本。保留检查部位、侧别、时间、阴性发现、可疑程度和排除范围。未见证据不等于已排除，无法排除不等于确诊。" +
                "区分患病率与发病率、风险与比值、筛查与诊断，保留 OR、RR、HR 和参照组。只翻译，不作诊疗判断。",
            TranslationDomain.ComputerScience =>
                "计算机与机器学习文本。区分准确率、精确率、召回率和浮点精度。按语境处理 attention、token、bias 和 inference。" +
                "保留大小写敏感的模型、数据集、接口、版本与指标名，不改动训练和测试条件。",
            TranslationDomain.Academic =>
                "学术文本。保留研究对象、设计、对照组及条件。区分估计与实测、假说与结论、相关与因果。",
            TranslationDomain.Everyday =>
                "日常沟通。使用自然、简明的口语或邮件表达，保留原有礼貌程度、语气、称呼、日期、时区、金额、链接及换行，不增加承诺或学术释义。",
            _ => ""
        };
        var builder = new StringBuilder();
        if (instruction.Length > 0) builder.Append('\n').Append(instruction);
        if (domain is TranslationDomain.Academic or TranslationDomain.Medical or TranslationDomain.ComputerScience)
        {
            builder.Append("\n先在内部逐句核对，再仅输出译文。保留 may、might、could、only、unless 及双重否定的作用范围。")
                .Append("未达到统计学显著性不等于没有效应或已证明等效。逐一核对 n、分母、基线、比较方向、置信区间、不等号、单位和引用。")
                .Append("严格区分百分点与相对百分比、从某值变到某值与变化了某值。不自行换算、舍入或补算。");
        }

        var reverse = direction == TranslationDirection.ChineseToEnglish;
        var preferred = (personal ?? []).Select(t => reverse
            ? new GlossaryEntry(t.Target, t.Source) : t).Where(t => t.AppearsIn(text)).ToArray();
        if (domain != TranslationDomain.Everyday)
        {
            var matched = Terms.Where(t => t.Domain == domain || t.Domain == TranslationDomain.Academic ||
                    domain == TranslationDomain.Medical && t.Domain == TranslationDomain.ComputerScience)
                .Select(t => reverse ? new GlossaryEntry(t.Chinese, t.English) : new GlossaryEntry(t.English, t.Chinese))
                .Where(t => t.AppearsIn(text) && !preferred.Any(p => p.Source.Contains(t.Source, StringComparison.OrdinalIgnoreCase)))
                .DistinctBy(t => t.Source, StringComparer.OrdinalIgnoreCase).OrderByDescending(t => t.Source.Length).Take(14).ToArray();
            if (matched.Length > 0)
            {
                builder.Append("\n术语候选（仅当语境相符时使用，不补写原文没有的缩写）");
                foreach (var term in matched)
                    builder.Append('\n').Append(term.Source).Append(" → ").Append(term.Target);
            }
        }
        if (preferred.Length > 0) builder.Append(GlossaryEntry.PromptFor(text, preferred));
        return builder.ToString();
    }
}
