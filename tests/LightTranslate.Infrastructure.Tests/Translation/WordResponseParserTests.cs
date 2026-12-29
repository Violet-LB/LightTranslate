using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.Infrastructure.Tests.Translation;

public sealed class WordResponseParserTests
{
    [Fact]
    public void TryParse_ReadsValidDictionaryJson()
    {
        const string json =
            """
            {
              "word": "example",
              "phonetic": "/ɪɡˈzæmpəl/",
              "senses": [
                {
                  "partOfSpeech": "名词",
                  "meanings": ["例子", "实例"]
                }
              ]
            }
            """;

        var parsed = WordResponseParser.TryParse(json, out var result);

        Assert.True(parsed);
        Assert.NotNull(result);
        Assert.Equal("example", result.Word);
        Assert.Equal("/ɪɡˈzæmpəl/", result.Phonetic);
        Assert.Equal(["例子", "实例"], result.Senses[0].Meanings);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"word":"example","phonetic":"/x/","senses":[]}""")]
    [InlineData("""{"word":"example","senses":[{"partOfSpeech":"名词","meanings":["例子"]}]}""")]
    public void TryParse_RejectsEmptyOrInvalidContent(string content)
    {
        Assert.False(WordResponseParser.TryParse(content, out var result));
        Assert.Null(result);
    }

    [Fact]
    public void TryParse_AcceptsJsonCodeFenceFallback()
    {
        const string content =
            """
            ```json
            {"word":"test","phonetic":"/test/","senses":[{"partOfSpeech":"名词","meanings":["测试"]}]}
            ```
            """;

        Assert.True(
            WordResponseParser.TryParse(content, out var result));
        Assert.Equal("test", result!.Word);
    }
}
