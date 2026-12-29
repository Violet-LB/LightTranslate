namespace LightTranslate.Core.Translation;

/// <summary>常见多义词的小型离线对照表。保留搭配，不根据应用名称猜测研究方向。</summary>
public static class SubjectMeanings
{
    private static WordSense Sense(string label, string meaning, string usage) => new(label,[meaning,usage]);
    private static readonly Dictionary<string,WordSense[]> Meanings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["precision"] = [Sense("分类","精确率","TP / (TP + FP)"), Sense("计算","数值精度","mixed precision 混合精度"), Sense("测量","精密度","重复测量结果的接近程度")],
        ["recall"] = [Sense("分类","召回率","TP / (TP + FN)"), Sense("记忆","回忆","free recall 自由回忆"), Sense("日常","召回","product recall 产品召回")],
        ["accuracy"] = [Sense("分类","准确率","正确预测的样本占比"), Sense("测量","准确度","测量结果与参考值的接近程度"), Sense("日常","准确性","factual accuracy 事实准确性")],
        ["resolution"] = [Sense("影像","分辨率","spatial resolution 空间分辨率"), Sense("病程","消退","resolution of symptoms 症状消退"), Sense("日常","解决","conflict resolution 冲突解决")],
        ["power"] = [Sense("统计","检验功效","在指定备择情形下拒绝零假设的概率"), Sense("工程","功率","power consumption 功耗"), Sense("数学","幂","to the third power 三次方")],
        ["control"] = [Sense("实验","对照","control group 对照组"), Sense("统计","控制","control for age 控制年龄因素"), Sense("日常","控制","quality control 质量控制")],
        ["significant"] = [Sense("统计","显著的","statistically significant 具有统计学显著性"), Sense("日常","重要的、可观的","a significant change 明显变化")],
        ["significance"] = [Sense("统计","显著性","significance level 显著性水平"), Sense("研究","意义","practical significance 实际意义")],
        ["sensitivity"] = [Sense("分类","灵敏度","实际阳性中被正确检出的比例"), Sense("研究","敏感性","sensitivity analysis 敏感性分析"), Sense("测量","灵敏度","输出变化与相应输入变化之比")],
        ["specificity"] = [Sense("分类","特异度","TN / (TN + FP)"), Sense("生物","特异性","binding specificity 结合特异性"), Sense("语言","具体性","lack of specificity 不够具体")],
        ["baseline"] = [Sense("模型","基线方法","baseline model 基线模型"), Sense("研究","基线","baseline characteristics 基线特征"), Sense("信号","基线","baseline drift 基线漂移")],
        ["bias"] = [Sense("统计","偏倚","selection bias 选择偏倚"), Sense("模型","偏置项","weight and bias 权重与偏置"), Sense("社会","偏见","gender bias 性别偏见")],
        ["variance"] = [Sense("统计","方差","explained variance 解释方差"), Sense("日常","差异","at variance with 与…不一致")],
        ["inference"] = [Sense("模型","推理","inference latency 推理时延"), Sense("统计","推断","causal inference 因果推断")],
        ["support"] = [Sense("分类","样本数","分类报告中各类别的真实样本量"), Sense("数学","支撑集","support of a distribution 分布的支撑集"), Sense("日常","支持","technical support 技术支持")],
        ["calibration"] = [Sense("模型","校准","置信度与实际频率的一致程度"), Sense("仪器","校准","sensor calibration 传感器校准")],
        ["attention"] = [Sense("模型","注意力","attention head 注意力头"), Sense("认知","注意","selective attention 选择性注意"), Sense("日常","关注","pay attention to 留意")],
        ["alignment"] = [Sense("模型","对齐","vision-language alignment 视觉语言对齐"), Sense("序列","比对","sequence alignment 序列比对"), Sense("排版","对齐","left alignment 左对齐")],
        ["embedding"] = [Sense("模型","嵌入表示","word embedding 词嵌入"), Sense("数学","嵌入","isometric embedding 等距嵌入"), Sense("组织学","包埋","paraffin embedding 石蜡包埋")],
        ["loss"] = [Sense("模型","损失","loss function 损失函数"), Sense("临床","丧失、减退","hearing loss 听力损失"), Sense("日常","损失、丢失","data loss 数据丢失")],
        ["positive"] = [Sense("分类","正类的","positive example 正例"), Sense("检验","阳性的","positive result 阳性结果"), Sense("日常","积极的","positive attitude 积极态度")],
        ["negative"] = [Sense("分类","负类的","negative sample 负样本"), Sense("检验","阴性的","negative result 阴性结果"), Sense("数学","负的","negative value 负值")],
        ["association"] = [Sense("统计","关联","observed association 观察到的关联"), Sense("日常","协会","professional association 专业协会")],
        ["finding"] = [Sense("影像","所见","imaging finding 影像学所见"), Sense("研究","发现","main finding 主要发现")],
        ["findings"] = [Sense("影像","检查所见","radiological findings 放射学所见"), Sense("研究","研究结果","key findings 主要发现")],
        ["impression"] = [Sense("影像","诊断意见","影像报告中的综合判断"), Sense("日常","印象","first impression 第一印象")],
        ["lead"] = [Sense("心电","导联","12-lead ECG 十二导联心电图"), Sense("化学","铅","元素符号 Pb"), Sense("日常","领导、带领","lead a team 带领团队")],
        ["trial"] = [Sense("研究","试验","randomized trial 随机试验"), Sense("行为","试次","single trial 单次试验"), Sense("日常","试用","trial period 试用期")],
        ["sample"] = [Sense("统计","样本","sample size 样本量"), Sense("实验","样品、标本","blood sample 血样"), Sense("信号","采样","sample rate 采样率")],
        ["validation"] = [Sense("模型","验证","validation set 验证集"), Sense("研究","验证","external validation 外部验证"), Sense("心理","认可","emotional validation 情绪认可")],
        ["conditioning"] = [Sense("模型","条件控制","text conditioning 文本条件控制"), Sense("统计","条件化","conditioning on X 以 X 为条件"), Sense("心理","条件作用","classical conditioning 经典条件作用")],
        ["depression"] = [Sense("心理","抑郁","depressive symptoms 抑郁症状"), Sense("心电","压低","ST-segment depression ST 段压低"), Sense("经济","萧条","economic depression 经济萧条")],
        ["confidence"] = [Sense("模型","置信度","confidence score 置信度分数"), Sense("统计","置信","confidence interval 置信区间"), Sense("日常","信心","have confidence in 对…有信心")]
    };

    public static WordDefinition? Lookup(string term) => Meanings.TryGetValue(term.Trim(), out var senses)
        ? new WordDefinition(term.Trim(), "", senses) : null;
}
