using LightTranslate.Core.Translation;

namespace LightTranslate.Core.Tests.Translation;

public sealed class FidelityTests
{
    [Theory]
    [InlineData("No treatment effect was observed.", "观察到治疗效果。", "否定")]
    [InlineData("A higher score may indicate a benefit.", "更高的分数代表获益。", "不确定")]
    [InlineData("Exposure was associated with the outcome.", "暴露导致该结局。", "因果")]
    [InlineData("There was no significant difference.", "两组没有差异。", "显著")]
    [InlineData("Performance decreased by 2%.", "性能提高了 2%。", "方向")]
    [InlineData("The difference was 2 percentage points.", "两组相差 2%。", "百分点")]
    [InlineData("A lesion cannot be excluded.", "已排除病灶。", "排除")]
    public void RiskCues_AreVisible(string source, string translation, string reason) =>
        Assert.Contains(FidelityCheck.Inspect(source, translation), v => v.Contains(reason));

    [Theory]
    [InlineData("No increase was observed.", "未见升高。")]
    [InlineData("This may improve accuracy.", "这可能提高准确率。")]
    [InlineData("Exposure was associated with the outcome.", "暴露与结局相关。")]
    [InlineData("There was no significant difference.", "未发现显著差异。")]
    [InlineData("The estimate decreased by 2%.", "估计值降低了 2%。")]
    [InlineData("The change was 2 percentage points.", "变化为 2 个百分点。")]
    [InlineData("A lesion cannot be excluded.", "无法排除病灶。")]
    public void FaithfulPairs_DoNotTripTheseCues(string source, string translated) =>
        Assert.Empty(FidelityCheck.Inspect(source, translated));

    [Theory]
    [InlineData("The patient cohort underwent MRI.", TranslationDomain.Medical)]
    [InlineData("An ablation study of the classifier.", TranslationDomain.ComputerScience)]
    [InlineData("The confidence interval spans zero.", TranslationDomain.Academic)]
    [InlineData("Please reschedule the meeting.", TranslationDomain.Everyday)]
    [InlineData("深度学习模型训练后进行消融实验。", TranslationDomain.ComputerScience)]
    [InlineData("队列中未发现临床差异。", TranslationDomain.Medical)]
    public void Domain_IsSelectedByLocalSignals(string text, TranslationDomain expected)
    {
        Assert.Equal(expected, TranslationExpertise.Resolve(text, TranslationDomain.Auto));
        Assert.Equal(TranslationDomain.Everyday, TranslationExpertise.Resolve(text, TranslationDomain.Everyday));
    }

    [Fact]
    public void SpecificTermsTakePriorityAndOnlyMatchingPairsAreIncluded()
    {
        var guide = TranslationExpertise.Guidance("A classifier with high recall.",
            TranslationDomain.Auto, TranslationDirection.EnglishToChinese, [new("recall", "查全率"), new("private", "隐私词")]);
        Assert.Contains("recall → 查全率", guide);
        Assert.DoesNotContain("recall → 召回率", guide);
        Assert.DoesNotContain("隐私词", guide);
        Assert.Contains("查全率 → recall", TranslationExpertise.Guidance("报告查全率。",
            TranslationDomain.Auto, TranslationDirection.ChineseToEnglish, [new("recall", "查全率")]));
        Assert.NotNull(TranslationExpertise.LocalMeaning("confidence interval", TranslationDomain.Auto));
        Assert.Null(TranslationExpertise.LocalMeaning("recall", TranslationDomain.Auto));
    }

    [Fact]
    public void ProfessionalRevision_RejectsChangedUnitsAndMissingFormula()
    {
        var flags = FidelityCheck.VerifyRevision(@"We report $x_i$ after 5 ms.",
            "5 秒后报告结果。", TranslationDirection.EnglishToChinese, []);
        Assert.Contains(flags, f => f.Contains("单位"));
        Assert.Contains(flags, f => f.Contains("公式"));
        Assert.NotEmpty(FidelityCheck.Inspect("没有观察到升高。", "An increase was observed.",
            TranslationDirection.ChineseToEnglish));
    }
}
