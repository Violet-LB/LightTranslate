using System.Diagnostics;
using System.Text;

namespace LightTranslate.Infrastructure.Documents;

/// <summary>BabelDOC（外部进程）一次翻译请求。</summary>
public sealed record BabelDocTranslationRequest(
    string SourcePath,
    string OutputDirectory,
    string Model,
    string BaseUrl,
    string ApiKey,
    bool ThinkingDisabled = true,
    string LanguageOut = "zh",
    string? Pages = null,
    string? ExecutablePath = null);

/// <summary>BabelDOC 翻译结果。Dual/Mono 为生成的双语/仅译文 PDF 路径。</summary>
public sealed record BabelDocTranslationResult(
    bool Succeeded,
    string Message,
    string? DualPath = null,
    string? MonoPath = null,
    string? TrackingPath = null);

/// <summary>
/// 调用本机 BabelDOC CLI（AGPL，独立进程，不随安装包分发）。只负责进程、日志与
/// 输出文件定位；API Key 只经命令行参数传给子进程，不写日志。
/// </summary>
public sealed class BabelDocTranslationService
{
    private static readonly string[] FixedArguments = [];

    /// <summary>按优先级列出可能的 babeldoc.exe 路径（配置 → 环境变量 → 安装目录 → PATH）。</summary>
    public static IReadOnlyList<string> ExecutableCandidates(string? configuredPath = null)
    {
        var candidates = new List<string>();
        void Add(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path) &&
                !candidates.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                candidates.Add(path);
            }
        }

        Add(configuredPath);
        Add(Environment.GetEnvironmentVariable("LIGHTTRANSLATE_BABELDOC"));
        var local = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LightTranslate",
            "tools",
            "babeldoc");
        Add(Path.Combine(local, "babeldoc.exe"));
        Add(Path.Combine(local, "Scripts", "babeldoc.exe"));
        Add(Path.Combine(AppContext.BaseDirectory, "tools", "babeldoc", "babeldoc.exe"));
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            Add(Path.Combine(directory.Trim(), "babeldoc.exe"));
        }

        return candidates;
    }

    public static string? FindExecutable(string? configuredPath = null) =>
        ExecutableCandidates(configuredPath).FirstOrDefault(File.Exists);

    public async Task<BabelDocTranslationResult> TranslateAsync(
        BabelDocTranslationRequest request,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!File.Exists(request.SourcePath))
        {
            return new BabelDocTranslationResult(false, "源 PDF 不存在。");
        }

        var executable = FindExecutable(request.ExecutablePath);
        if (executable is null)
        {
            return new BabelDocTranslationResult(
                false,
                "未找到 babeldoc.exe。可在「设置 → 文档翻译」中安装或修复 BabelDOC，"
                + "或设置环境变量 LIGHTTRANSLATE_BABELDOC 指向 babeldoc.exe。");
        }

        var outputDirectory = Path.Combine(
            request.OutputDirectory,
            $"babeldoc-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outputDirectory);
        var workingDirectory = Path.Combine(outputDirectory, "work");
        Directory.CreateDirectory(workingDirectory);

        var arguments = new List<string>
        {
            "--openai",
            "--openai-model", request.Model,
            "--openai-base-url", request.BaseUrl,
            "--openai-api-key", request.ApiKey,
            "--files", request.SourcePath,
            "--lang-out", request.LanguageOut,
            "--output", outputDirectory,
            "--working-dir", workingDirectory,
            "--watermark-output-mode", "no_watermark",
            "--primary-font-family", "serif"
        };
        if (request.ThinkingDisabled)
        {
            arguments.Add("--openai-thinking");
            arguments.Add("disabled");
        }

        if (!string.IsNullOrWhiteSpace(request.Pages))
        {
            arguments.Add("--pages");
            arguments.Add(request.Pages);
        }

        arguments.AddRange(FixedArguments);

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = outputDirectory,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            },
            EnableRaisingEvents = true
        };
        foreach (var argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        // Python 默认按控制台代码页写日志，中文/箭头会抛 UnicodeEncodeError（不影响退出码，
        // 但会刷满 stderr）。强制 UTF-8 并关掉 rich 的颜色，日志才能正常回显。
        process.StartInfo.Environment["PYTHONUTF8"] = "1";
        process.StartInfo.Environment["PYTHONIOENCODING"] = "utf-8";
        process.StartInfo.Environment["NO_COLOR"] = "1";

        try
        {
            progress?.Report($"启动 BabelDOC：{Path.GetFileName(request.SourcePath)}");
            process.Start();
        }
        catch (Exception exception)
        {
            return new BabelDocTranslationResult(
                false,
                $"无法启动 BabelDOC：{exception.Message}");
        }

        using var registration = cancellationToken.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
                // 进程已退出。
            }
        });

        var stdout = PumpAsync(process.StandardOutput, progress, request.ApiKey);
        var stderr = PumpAsync(process.StandardError, progress, request.ApiKey);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
            await Task.WhenAll(stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            return new BabelDocTranslationResult(false, "已取消。");
        }

        if (process.ExitCode != 0)
        {
            return new BabelDocTranslationResult(
                false,
                $"BabelDOC 退出码 {process.ExitCode}，请查看日志。");
        }

        var produced = Directory
            .GetFiles(outputDirectory, "*.pdf", SearchOption.AllDirectories)
            .Where(path => !string.Equals(
                Path.GetFullPath(path),
                Path.GetFullPath(request.SourcePath),
                StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ToArray();
        var dual = produced.FirstOrDefault(path =>
            path.Contains(".dual.", StringComparison.OrdinalIgnoreCase));
        var mono = produced.FirstOrDefault(path =>
            path.Contains(".mono.", StringComparison.OrdinalIgnoreCase));
        if (dual is null && mono is null)
        {
            return new BabelDocTranslationResult(
                false,
                "BabelDOC 已结束，但没有找到生成的 PDF。");
        }

        var tracking = Directory
            .GetFiles(outputDirectory, "translate_tracking.json", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();

        return new BabelDocTranslationResult(
            true,
            "BabelDOC 翻译完成。",
            dual,
            mono,
            tracking);
    }

    private static async Task PumpAsync(
        StreamReader reader,
        IProgress<string>? progress,
        string apiKey)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                progress?.Report(string.IsNullOrEmpty(apiKey) ? line :
                    line.Replace(apiKey, "[已隐藏凭据]", StringComparison.Ordinal));
            }
        }
    }
}
