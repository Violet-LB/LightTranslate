using System.IO;
using System.Text.Json;

namespace LightTranslate.App;

internal static class TechnicalDiagnostics
{
    private static readonly object SyncRoot = new();

    internal static void Write(string eventName, object? details = null)
    {
        var path = Environment.GetEnvironmentVariable(
            "LIGHTTRANSLATE_DIAGNOSTICS_PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var entry = JsonSerializer.Serialize(
                new
                {
                    timestampUtc = DateTimeOffset.UtcNow,
                    eventName,
                    details
                });

            lock (SyncRoot)
            {
                File.AppendAllText(path, entry + Environment.NewLine);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
