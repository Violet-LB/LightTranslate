using System.Text.Json;
using LightTranslate.Core.Translation;

namespace LightTranslate.Infrastructure.Translation;

public static class WordResponseParser
{
    public static bool TryParse(
        string? content,
        out WordDefinition? definition)
    {
        definition = null;
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(StripCodeFence(content));
            var root = document.RootElement;
            var word = GetRequiredString(root, "word");
            var phonetic = GetRequiredString(root, "phonetic");

            if (!root.TryGetProperty("senses", out var sensesElement) ||
                sensesElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var senses = new List<WordSense>();
            foreach (var senseElement in sensesElement.EnumerateArray())
            {
                var partOfSpeech = GetRequiredString(
                    senseElement,
                    "partOfSpeech");
                if (!senseElement.TryGetProperty(
                        "meanings",
                        out var meaningsElement) ||
                    meaningsElement.ValueKind != JsonValueKind.Array)
                {
                    return false;
                }

                var meanings = meaningsElement
                    .EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString()?.Trim())
                    .Where(item => !string.IsNullOrWhiteSpace(item))
                    .Cast<string>()
                    .ToArray();
                if (meanings.Length == 0)
                {
                    return false;
                }

                senses.Add(new WordSense(partOfSpeech, meanings));
            }

            if (senses.Count == 0)
            {
                return false;
            }

            definition = new WordDefinition(word, phonetic, senses);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static string GetRequiredString(
        JsonElement element,
        string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value) ||
            value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new InvalidOperationException(
                $"缺少必需字段 {propertyName}。");
        }

        return value.GetString()!.Trim();
    }

    private static string StripCodeFence(string content)
    {
        var trimmed = content.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var firstNewLine = trimmed.IndexOf('\n');
        var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
        return firstNewLine >= 0 && lastFence > firstNewLine
            ? trimmed[(firstNewLine + 1)..lastFence].Trim()
            : trimmed;
    }
}
