using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;

namespace LightTranslate.Core.Tests.Documents;

public sealed class AcademicPageTests
{
    private static ScreenRect Box => new(0,0,612,792);
    private static DocumentWord W(string label,double x,double y,double w,double pts=10) =>
        new(label,new ScreenRect(x,y,w,8),new DocumentBlockStyle(pts),false,false);

    private static List<DocumentWord> Columns(double offset=0)
    {
        var words=new List<DocumentWord>{W("Across the entire article",88,48,440,22),W("Two authors",135,77,312,12)};
        for(int y=0;y<29;y++)
            for(int x=0;x<6;x++)
            {
                words.Add(W($"left{y}_{x}",49+x*42,115+y*12,x==5 && y%3==1?41.4:41));
                words.Add(W($"right{y}_{x}",312+x*42,115+y*12+offset,41));
            }
        return words;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(6.5)]
    public void TwoPercentagePointCutoffDoesNotLoseNarrowJournalColumns(double offset)
    {
        var words=Columns(offset);
        var layout=DocumentColumnPolicy.Detect(Box,words);
        Assert.True(layout.IsMultiColumn);
        var gap=Assert.Single(layout.Gutters);
        Assert.InRange(gap.Width,11,12.5);
        var result=DocumentTextBlockBuilder.BuildLines(new(1,Box,words,layout));
        Assert.Equal(words.Count,result.Sum(x=>x.Line.WordRects.Count));
        Assert.Equal(60,result.Count);
        var body=result.Where(x=>x.Line.Rect.Top>90).ToList();
        Assert.All(body.Take(29),g=>Assert.True(g.Line.Rect.Right<=301));
        Assert.All(body.Skip(29),g=>Assert.True(g.Line.Rect.Left>=311));
    }

    [Fact]
    public void MidpageFullWidthInterruptDoesNotDuplicateOrInterleave()
    {
        var words=Columns();
        words=words.Select(w=>w.Rect.Top>=284 ? w with {Rect=w.Rect with {Y=w.Rect.Top+80}} : w).ToList();
        words.Add(W("centered insert",94,299,420,16));
        var result=DocumentTextBlockBuilder.BuildLines(new(1,Box,words,DocumentColumnLayout.Single));
        Assert.Equal(words.Count,result.Sum(x=>x.Line.WordRects.Count));
        Assert.Single(result, x=>x.Line.Text=="centered insert");
        var groups=result.GroupBy(x=>x.ParagraphIndex).ToArray();
        Assert.All(groups,g=>Assert.False(g.Any(l=>l.Line.Text.Contains("left"))&&g.Any(l=>l.Line.Text.Contains("right"))));
    }

    [Fact]
    public void SingleColumnAndNarrowWordSpacingStaySingleEvenAfterTwoDoubleColumnPages()
    {
        var words=Enumerable.Range(0,27).SelectMany(i=>new[]{
            W("a",60,75+i*12,120),W("b",186,75+i*12,114),W("c",310,75+i*12,110),W("d",426,75+i*12,114)}).ToList();
        Assert.False(DocumentColumnPolicy.Detect(Box,words).IsMultiColumn);
        var guide=new ScreenRect(300,0,12,792);
        var uninterrupted=Enumerable.Range(0,27).Select(i=>W("wide paragraph",48,65+i*14,510)).ToArray();
        Assert.False(DocumentColumnPolicy.ForPage(Box,uninterrupted,[guide,guide]).IsMultiColumn);
    }

    [Theory]
    [InlineData("I. INTRODUCTION",true)]
    [InlineData("IV. EXPERIMENTS",true)]
    [InlineData("3.2 Related Work",true)]
    [InlineData("2 Methods",true)]
    [InlineData("参考文献",true)]
    [InlineData("A. Lee is with the laboratory.",false)]
    [InlineData("The abstract is short.",false)]
    [InlineData("Figure 1 shows an example.",false)]
    [InlineData("A. Introduction to the data",false)]
    public void DistinguishesRomanAndArabicHeadings(string text,bool expected) =>
        Assert.Equal(expected,AcademicParagraphs.IsHeading(text,new DocumentBlockStyle(10)));

    [Theory]
    [InlineData("phrase-","level risks","phrase-level risks")]
    [InlineData("model-","agnostic framework","model-agnostic framework")]
    [InlineData("classifi-","cation task","classification task")]
    [InlineData("https://example.org/","data","https://example.org/data")]
    public void PreservesAcademicCompounds(string first,string last,string expected)
        => Assert.Equal(expected,DocumentTextBlockBuilder.BuildParagraphText([first,last]));

    [Fact]
    public void AbstractAndKeywordsAreIndependentAndTranslatable()
    {
        Assert.True(AcademicParagraphs.IsAbstract("Abstract—Examples"));
        Assert.True(AcademicParagraphs.IsAbstract("摘 要：这里是摘要"));
        Assert.False(AcademicParagraphs.IsAbstract("Abstract reasoning often uses symbols."));
        Assert.True(AcademicParagraphs.IsKeywords("Index Terms—accuracy"));
        Assert.True(AcademicParagraphs.IsKeywords("Keywords: testing"));
        Assert.True(AcademicParagraphs.IsKeywords("关键词：诊断"));
        Assert.False(AcademicParagraphs.IsKeywords("Keywords help retrieval."));
        Assert.True(DocumentBlockClassifier.IsSkipped(DocumentBlockKind.Author));
        Assert.False(DocumentBlockClassifier.IsSkipped(DocumentBlockKind.Abstract));
    }

    [Theory]
    [InlineData(1,0)]
    [InlineData(5,2)]
    [InlineData(25,20)]
    [InlineData(120,89)]
    public void MarginLayoutKeepsEveryAnnotationVisibleAndSeparate(int count,int selected)
    {
        var cards=Enumerable.Range(0,count).Select(i=> new MarginPlacement(i%2==0?180:218, i==selected?330:56)).ToArray();
        var tops=MarginLayout.Arrange(cards,950,selected);
        Assert.Equal(count,tops.Length);
        Assert.All(tops,y=>Assert.True(y>=-.0001 && double.IsFinite(y)));
        for(int i=1;i<count;i++) Assert.True(tops[i]>=tops[i-1]+cards[i-1].Height+8.99);
        if(count<10)Assert.True(tops.Last()+cards.Last().Height<=950.01);
    }
}
