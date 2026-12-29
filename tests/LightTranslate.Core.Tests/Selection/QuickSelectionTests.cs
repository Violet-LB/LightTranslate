using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Selection;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;

namespace LightTranslate.Core.Tests.Selection;

public sealed class QuickSelectionTests
{
    [Theory]
    [InlineData("“precision,”", "precision")]
    [InlineData("patient-level.", "patient-level")]
    [InlineData("  child's  ", "child's")]
    [InlineData("(validation)", "validation")]
    public void WordBoundary_IgnoresSurroundingPunctuation(string raw, string expected)
    {
        var word = QuickSelection.Prepare(raw)!;
        Assert.Equal(expected, word.Text);
        Assert.Equal(TranslationMode.Word, word.Mode);
        Assert.Equal(raw.Trim(), word.Original);
    }

    [Theory]
    [InlineData("中文翻译", true)]
    [InlineData("请帮我复现这个 Transformer 实验。", true)]
    [InlineData("What does 精确率 mean in this paragraph?", false)]
    [InlineData("AUC", false)]
    [InlineData("请在明天下午 3 点开会。", true)]
    public void DirectionUsesCurrentSelectionOnly(string input, bool chinese) =>
        Assert.Equal(chinese, QuickSelection.Prepare(input)!.IsChinese);

    [Fact]
    public void ChineseAndCleanupCanBeDisabled()
    {
        Assert.Null(QuickSelection.Prepare("这是中文。", allowChinese: false));
        Assert.Equal("More text can\nbe selected", QuickSelection.Prepare("More text can\nbe selected", clean: false)!.Text);
    }

    [Theory]
    [InlineData("password=hypothetical")]
    [InlineData("API_KEY: example-example-only")]
    [InlineData("authorization: Bearer notarealcredential")]
    [InlineData("-----BEGIN PRIVATE KEY-----")]
    [InlineData("密钥：")] // No useful text in an isolated sensitive label.
    [InlineData("我的密码：这是虚构的测试数据")]
    [InlineData("API key = private-test-value")]
    [InlineData("1234.567")]
    [InlineData("  ")]
    public void SuppressesUnusableOrClearlySensitiveText(string value) =>
        Assert.Null(QuickSelection.Prepare(value));

    [Theory]
    [InlineData("We measure the classiﬁ-\ncation accuracy.", "We measure the classification accuracy.")]
    [InlineData("The patient-\nlevel split was fixed.", "The patient-level split was fixed.")]
    [InlineData("Use multi-\nmodal features.", "Use multi-modal features.")]
    [InlineData("The model was trained\non paired samples.", "The model was trained on paired samples.")]
    [InlineData("The value is -0.15.\n\nNext.", "The value is -0.15.\n\nNext.")]
    [InlineData("Study findings\n1. First\n2. Second", "Study findings\n1. First\n2. Second")]
    [InlineData("$$\ny = x^2\n$$", "$$\ny = x^2\n$$")]
    [InlineData("out\u00ad\ncome", "outcome")]
    [InlineData("A ```code\nblock of text\nwith breaks\n```", "A ```code\nblock of text\nwith breaks\n```")]
    public void SelectionCleanup_PreservesStructure(string raw, string expected) =>
        Assert.Equal(expected, QuickSelection.CleanText(raw));

    [Theory]
    [InlineData(1270, 730, 0, 0)]
    [InlineData(25, 14, 0, 0)]
    [InlineData(-12, 492, -1280, 0)]
    [InlineData(1248, -12, 0, -740)]
    public void Placement_AvoidsSelectionNearScreenEdges(int x, int y, int left, int top)
    {
        var work = new ScreenRect(left, top, 1280, 740);
        var selection = new ScreenRect(x - 50, y - 12, 54, 22);
        var size = new ScreenSize(430, 314);
        var point = SelectionPosition.Find(new(x, y), size, work, selection, 8);
        var window = new ScreenRect(point.X, point.Y, size.Width, size.Height);
        Assert.True(work.Contains(window));
        Assert.False(window.IntersectsWith(selection));
        Assert.False(window.Contains(new ScreenRect(x, y, 0, 0)));
    }

    [Fact]
    public void Collection_IsExplicitAndDoesNotDuplicateOrOverwrite()
    {
        var tray = new ExcerptTray();
        Assert.Null(tray.Snapshot());
        tray.Add("First.", null, "Reader", TranslationDirection.EnglishToChinese);
        tray.Add("First.", "第一段。", "Reader", TranslationDirection.EnglishToChinese);
        tray.Add("First.", "第二种译法", "Other", TranslationDirection.EnglishToChinese);
        tray.Add("谢谢。", "Thanks.", "Writer", TranslationDirection.ChineseToEnglish);
        var result = tray.Snapshot()!;
        Assert.Equal(2, result.Notes.Count);
        Assert.Equal("Reader", result.Notes[0].Origin);
        Assert.Equal("第一段。", result.Layout.Blocks[0].Translation);
        Assert.Equal(TranslationDirection.ChineseToEnglish, result.Layout.Blocks[1].Direction);
        tray.Clear();
        Assert.Null(tray.Snapshot());
        Assert.Equal(2, result.Layout.Blocks.Count);
    }
}
