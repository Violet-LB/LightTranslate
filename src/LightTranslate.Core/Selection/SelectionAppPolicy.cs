namespace LightTranslate.Core.Selection;

public sealed class SelectionAppPolicy
{
    private const int MaximumEntryCount = 200;
    private const int MaximumEntryLength = 128;

    private static readonly HashSet<string> ClipboardFallbackBlocked =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "cmd",
            "conhost",
            "openconsole",
            "powershell",
            "pwsh",
            "windowsterminal",
            "wt"
        };

    private static readonly HashSet<string> UiAutomationPreferred =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "chrome",
            "msedge"
        };

    private static readonly HashSet<string> OcrFallbackPreferred =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "FoxitPDFEditor"
        };

    private static readonly HashSet<string> ClipboardStabilizationRequired =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "FoxitPDFEditor"
        };

    private readonly HashSet<string> _disabledApplications;

    public SelectionAppPolicy(
        IEnumerable<string>? disabledApplications)
    {
        _disabledApplications = new HashSet<string>(
            NormalizeEntries(disabledApplications),
            StringComparer.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<string>
        RecommendedDisabledApplications { get; } =
        [
            "WindowsTerminal",
            "cmd",
            "powershell",
            "pwsh"
        ];

    public bool IsAllowed(string? processName)
    {
        var normalized = NormalizeProcessName(processName);
        return normalized.Length > 0 &&
               !_disabledApplications.Contains(normalized);
    }

    public bool CanUseClipboardFallback(string? processName)
    {
        var normalized = NormalizeProcessName(processName);
        return IsAllowed(normalized) &&
               !ClipboardFallbackBlocked.Contains(normalized);
    }

    public bool CanUseUiAutomation(string? processName)
    {
        var normalized = NormalizeProcessName(processName);
        return IsAllowed(normalized) &&
               UiAutomationPreferred.Contains(normalized);
    }

    public bool CanUseOcrFallback(string? processName)
    {
        var normalized = NormalizeProcessName(processName);
        return IsAllowed(normalized) &&
               OcrFallbackPreferred.Contains(normalized);
    }

    public bool RequiresClipboardStabilization(string? processName)
    {
        var normalized = NormalizeProcessName(processName);
        return IsAllowed(normalized) &&
               ClipboardStabilizationRequired.Contains(normalized);
    }

    public static string[] ParseEntries(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : NormalizeEntries(
                    text.Split(
                        ['\r', '\n', ',', ';'],
                        StringSplitOptions.TrimEntries |
                        StringSplitOptions.RemoveEmptyEntries))
                .ToArray();

    public static IReadOnlyList<string> NormalizeEntries(
        IEnumerable<string>? entries)
    {
        if (entries is null)
        {
            return [];
        }

        var normalized = new List<string>();
        var seen = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var processName = NormalizeProcessName(entry);
            if (processName.Length == 0 ||
                processName.Length > MaximumEntryLength ||
                !seen.Add(processName))
            {
                continue;
            }

            normalized.Add(processName);
            if (normalized.Count == MaximumEntryCount)
            {
                break;
            }
        }

        return normalized;
    }

    public static string NormalizeProcessName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim().Trim('"');
        try
        {
            trimmed = Path.GetFileName(trimmed);
        }
        catch (ArgumentException)
        {
            return string.Empty;
        }

        if (trimmed.EndsWith(
                ".exe",
                StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4];
        }

        return trimmed.Trim();
    }
}
