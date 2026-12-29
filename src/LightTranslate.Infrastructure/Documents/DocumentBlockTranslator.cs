using System.Collections.Concurrent;
using System.Text;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Selection;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.Infrastructure.Documents;

/// <summary>块翻译的结果：更新后的块 + 契约要求的结果形状。</summary>
public sealed record DocumentBlockTranslationOutcome(
    DocumentBlock Block,
    DocumentBlockTranslation Result);

/// <summary>
/// 逐块翻译：并发、请求间隔与退避重试参数全部取自
/// <see cref="DocumentTranslationPolicy"/>。只翻 <see cref="DocumentBlock.IsTranslatable"/>
/// 的块，其余直接置 Skipped 并带中文原因。任何异常都收敛成
/// <see cref="DocumentBlockTranslation.Failed"/>，绝不抛给 UI。
/// </summary>
public sealed class DocumentBlockTranslator
{
    private readonly ITranslationService _translationService;
    private readonly TranslationServiceOptions _options;
    private readonly string _documentTitle;
    private readonly IReadOnlyDictionary<string, string>? _sectionContexts;
    private readonly IReadOnlyList<GlossaryEntry> _terms;
    private readonly SemaphoreSlim _slots = new(
        DocumentTranslationPolicy.MaxConcurrency,
        DocumentTranslationPolicy.MaxConcurrency);
    private readonly ConcurrentDictionary<string, string> _cache =
        new(StringComparer.Ordinal);

    private readonly object _rateLock = new();
    private DateTime _nextRequestUtc = DateTime.MinValue;

    /// <summary>
    /// <paramref name="documentTitle"/> 与 <paramref name="sectionContexts"/> 用于把
    /// "文档标题 + 当前小节"注入 system prompt：不增加请求次数，也不改并发/限速/重试。
    /// 两者都可省略，省略时提示词与旧行为逐字一致。
    /// </summary>
    public DocumentBlockTranslator(
        ITranslationService translationService,
        TranslationServiceOptions options,
        string documentTitle = "",
        IReadOnlyDictionary<string, string>? sectionContexts = null,
        IReadOnlyList<GlossaryEntry>? terms = null)
    {
        _translationService = translationService ??
            throw new ArgumentNullException(nameof(translationService));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _documentTitle = DocumentSectionContextPolicy.NormalizeContextText(
            documentTitle);
        _sectionContexts = sectionContexts;
        _terms = terms ?? [];
    }

    /// <summary>每块开始/结束各推一次状态；由 <see cref="DocumentTranslator"/> 接上。</summary>
    public IProgress<DocumentStatusUpdate>? StatusSink { get; set; }
    // 只有单块、单次请求且不含待恢复的标记时，才允许显示逐字草稿。
    internal IProgress<string>? PreviewSink { get; init; }
    internal IProgress<DocumentRetry>? RetrySink { get; init; }

    /// <summary>最近一次推送的进度快照（并发下顺序不固定，只用于诊断）。</summary>
    public DocumentTranslationProgress LastProgress { get; private set; } =
        DocumentTranslationProgress.Empty;

    /// <summary>本次运行里跳过、失败、成功的块数，供测试与日志使用。</summary>
    public int SkippedCount => Volatile.Read(ref _skippedCount);

    public int FailedCount => Volatile.Read(ref _failedCount);

    public int SucceededCount => Volatile.Read(ref _succeededCount);

    /// <summary>
    /// 翻译一批块。返回顺序与入参一致，每个块都有一条结果（成功、失败或跳过）。
    /// </summary>
    public async Task<IReadOnlyList<DocumentBlockTranslationOutcome>>
        TranslateBlocksAsync(
            IReadOnlyList<DocumentBlock> blocks,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        if (blocks.Count == 0)
        {
            return [];
        }

        var tracker = new ProgressTracker(
            blocks.Count,
            report: update =>
            {
                LastProgress = update.Progress;
                StatusSink?.Report(update);
            });
        var outcomes = new DocumentBlockTranslationOutcome[blocks.Count];
        var next = -1;
        var workers = Math.Min(DocumentTranslationPolicy.MaxConcurrency, blocks.Count);

        async Task WorkerAsync()
        {
            while (true)
            {
                var index = Interlocked.Increment(ref next);
                if (index >= blocks.Count)
                {
                    return;
                }

                outcomes[index] = await TranslateOneAsync(
                    blocks[index],
                    tracker,
                    cancellationToken);
            }
        }

        var tasks = new List<Task>(workers);
        for (var i = 0; i < workers; i++)
        {
            tasks.Add(Task.Run(WorkerAsync, CancellationToken.None));
        }

        await Task.WhenAll(tasks);
        return outcomes;
    }

    /// <summary>翻译单个块（用户在阅读器里点"重试此段"）。</summary>
    public async Task<DocumentBlockTranslation> TranslateBlockAsync(
        DocumentBlock block,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(block);
        var tracker = new ProgressTracker(
            1,
            report: update => LastProgress = update.Progress);
        var outcome = await TranslateOneAsync(block, tracker, cancellationToken);
        return outcome.Result;
    }

    /// <summary>清空指纹缓存（换模型或换服务后强制重译）。</summary>
    public void ClearCache() => _cache.Clear();

    private async Task<DocumentBlockTranslationOutcome> TranslateOneAsync(
        DocumentBlock block,
        ProgressTracker tracker,
        CancellationToken cancellationToken)
    {
        if (!block.IsTranslatable)
        {
            var reason = block.SkipReason.Length > 0
                ? block.SkipReason
                : DocumentBlockClassifier.SkipReasonFor(block.Kind);
            var skippedBlock = block with
            {
                Status = DocumentBlockStatus.Skipped,
                SkipReason = reason,
                Translation = null
            };
            var skippedResult = DocumentBlockTranslation.Ok(block.Id, string.Empty);
            Interlocked.Increment(ref _skippedCount);
            tracker.FinishSkipped(skippedBlock, skippedResult);
            return new DocumentBlockTranslationOutcome(
                skippedBlock,
                skippedResult);
        }

        tracker.Begin(block with { Status = DocumentBlockStatus.Translating });
        var translation = await TranslateCoreAsync(block, cancellationToken);
        if (translation.Succeeded)
        {
            var completed = block with
            {
                Status = DocumentBlockStatus.Done,
                Translation = translation.Translation,
                FailureMessage = string.Empty
            };
            Interlocked.Increment(ref _succeededCount);
            tracker.FinishSucceeded(completed, translation);
            return new DocumentBlockTranslationOutcome(completed, translation);
        }

        var failed = block with
        {
            Status = DocumentBlockStatus.Failed,
            Translation = null,
            FailureMessage = translation.FailureMessage
        };
        Interlocked.Increment(ref _failedCount);
        tracker.FinishFailed(failed, translation);
        return new DocumentBlockTranslationOutcome(failed, translation);
    }

    private int _skippedCount;

    private int _failedCount;

    private int _succeededCount;

    private async Task<DocumentBlockTranslation> TranslateCoreAsync(
        DocumentBlock block,
        CancellationToken cancellationToken)
    {
        if (QuickSelection.IsSensitive(block.Text))
            return DocumentBlockTranslation.Failed(block.Id,"本段可能含有凭据，未发送。");
        if (block.SourceHash.Length > 0 &&
            _cache.TryGetValue(block.SourceHash, out var cached))
        {
            return DocumentBlockTranslation.Ok(block.Id, cached);
        }

        var prepared = ProtectedDocumentText.Prepare(block.Text);
        var segments = SplitToSegments(prepared.Value);
        if (segments.Count == 0)
        {
            return DocumentBlockTranslation.Failed(
                block.Id,
                "该段没有可翻译的文字，已保留原文。");
        }

        var translations = new List<string>(segments.Count);
        foreach (var segment in segments)
        {
            if (segment.Length > DocumentTranslationPolicy.MaxSegmentCharacters)
                return DocumentBlockTranslation.Failed(block.Id, "段落过长且没有安全的分隔位置，已保留原文。");
            var translated = await TranslateSegmentAsync(
                segment,
                block,
                prepared.IsProtected,
                segments.Count == 1 && !prepared.IsProtected ? PreviewSink : null,
                cancellationToken);
            if (!translated.Succeeded)
            {
                return DocumentBlockTranslation.Failed(
                    block.Id,
                    translated.FailureMessage);
            }

            translations.Add(translated.Translation);
        }

        if (!prepared.TryRestore(MergeSegments(translations), out var merged))
            return DocumentBlockTranslation.Failed(block.Id,
                "模型遗漏或改变了公式、代码标记，已保留原文。可单段重译或手动修订。");
        if (merged.Length == 0)
        {
            return DocumentBlockTranslation.Failed(
                block.Id,
                "服务返回空译文，已保留原文。");
        }

        if (block.SourceHash.Length > 0)
        {
            _cache[block.SourceHash] = merged;
        }

        return DocumentBlockTranslation.Ok(block.Id, merged);
    }

    private async Task<DocumentBlockTranslation> TranslateSegmentAsync(
        string segment,
        DocumentBlock block,
        bool protect,
        IProgress<string>? preview,
        CancellationToken cancellationToken)
    {
        var options=BuildOptions(block,segment,protect);
        if (QuickSelection.IsSensitive(options.SystemPromptOverride ?? string.Empty))
            return DocumentBlockTranslation.Failed(block.Id,"文档上下文或术语可能含有凭据，未发送本段。");
        var attempts = DocumentTranslationPolicy.MaxRetries + 1;
        var lastMessage = "翻译失败，已保留原文。";
        var retries = 0;
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 限速槽只在"真的发请求"期间占用：退避等待必须把槽让出去，
            // 否则被限流的块会把并发度整体拖住。
            TranslationFailureKind? failure=null;
            await WaitForSlotAsync(cancellationToken);
            try
            {
                if (attempt>0) RetrySink?.Report(new(attempt,DocumentTranslationPolicy.MaxRetries,0,null));
                var result = await _translationService.TranslateAsync(
                    segment,
                    TranslationMode.Paragraph,
                    options,
                    preview,
                    cancellationToken);
                var text = (result?.Text ?? string.Empty).Trim();
                if (text.Length > 0)
                {
                    return DocumentBlockTranslation.Ok(block.Id, text);
                }

                lastMessage = "服务返回空译文，已保留原文。";
                if (attempt + 1 >= attempts)
                {
                    break;
                }

                retries++;
                continue;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (TranslationException exception)
            {
                lastMessage = DescribeFailure(exception);

                // 鉴权 / 计费 / 配置类错误重试多少次都一样：直接失败，
                // 不要用几次退避（最长十几秒）假装还在努力。
                if (!DocumentTranslationPolicy.IsRetryable(exception.Kind) ||
                    attempt + 1 >= attempts)
                {
                    break;
                }

                retries++;
                failure=exception.Kind;
            }
            catch (Exception exception) when (exception is HttpRequestException or
                IOException or InvalidOperationException or ArgumentException or
                System.Text.Json.JsonException)
            {
                lastMessage = "翻译请求失败，已保留原文。";
                if (attempt + 1 >= attempts)
                {
                    break;
                }

                retries++;
                failure=exception is HttpRequestException
                    ? TranslationFailureKind.NetworkUnavailable
                    : TranslationFailureKind.Unknown;
            }
            finally
            {
                _slots.Release();
            }
            if (failure is { } kind)
            {
                var delay=DocumentTranslationPolicy.RetryDelayFor(kind,attempt);
                RetrySink?.Report(new(retries,DocumentTranslationPolicy.MaxRetries,delay,kind));
                await Task.Delay(delay,cancellationToken);
            }
        }

        return DocumentBlockTranslation.Failed(
            block.Id,
            retries > 0
                ? $"{lastMessage}（已重试 {retries} 次）"
                : lastMessage);
    }

    /// <summary>
    /// 文档块用文档专用 system prompt；图注/表注/表内说明用更短的图注提示词。
    /// 有文档上下文（文档标题 + 当前小节）时追加到提示词末尾，帮模型保持术语、
    /// 人称与语气一致；没有上下文时提示词与旧行为逐字一致。
    /// 其余字段（Key、地址、模型、超时）一个都不能丢。
    /// </summary>
    private TranslationServiceOptions BuildOptions(DocumentBlock block, string segment, bool protect)
    {
        var caption = block.Kind is DocumentBlockKind.FigureCaption or
            DocumentBlockKind.TableCaption or
            DocumentBlockKind.TableNote;
        var prompt = block.Direction == TranslationDirection.ChineseToEnglish
            ? TranslationPrompts.ChineseToEnglishSystemPrompt : caption
            ? TranslationPrompts.DocumentCaptionSystemPrompt
            : TranslationPrompts.DocumentSystemPrompt;
        var context = BuildDocumentContext(block);
        return _options with
        {
            Direction = block.Direction,
            SkipMathRepair = protect,
            SystemPromptOverride = prompt + context + TranslationExpertise.Guidance(
                segment, _options.Domain, block.Direction, _terms, document: true, context: context) +
                (protect ? ProtectedDocumentText.Instruction : string.Empty)
        };
    }

    /// <summary>
    /// "文档上下文：标题《…》；当前小节：…。请保持术语、人称与语气一致。"
    /// 没有任何上下文时返回空串。标题与小节都来自文件内容，已经过
    /// <see cref="DocumentSectionContextPolicy.NormalizeContextText"/> 折叠空白
    /// 与截断，不能靠换行伪造新的提示词段落。
    /// </summary>
    private string BuildDocumentContext(DocumentBlock block)
    {
        var title = _documentTitle;
        var section = string.Empty;
        if (_sectionContexts is not null &&
            _sectionContexts.TryGetValue(block.Id, out var mapped))
        {
            section = DocumentSectionContextPolicy.NormalizeContextText(mapped);
        }

        // 小节回退到文档标题时不要重复注入。
        if (title.Length > 0 && section.Length > 0 &&
            string.Equals(section, title, StringComparison.Ordinal))
        {
            section = string.Empty;
        }

        if (title.Length == 0 && section.Length == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder("\n\n文档上下文：");
        if (title.Length > 0)
        {
            builder.Append("标题《").Append(title).Append('》');
        }

        if (section.Length > 0)
        {
            if (title.Length > 0)
            {
                builder.Append('；');
            }

            builder.Append("当前小节：").Append(section);
        }

        builder.Append("。请保持术语、人称与语气一致。");
        return builder.ToString();
    }

    private static string DescribeFailure(TranslationException exception) =>
        string.IsNullOrWhiteSpace(exception.UserMessage)
            ? "翻译失败，已保留原文。"
            : exception.UserMessage;

    /// <summary>
    /// 超长块按句边界切分，每段不超过 <see cref="DocumentTranslationPolicy.MaxSegmentCharacters"/>。
    /// 句边界切不开时返回单段，由编排层按"整块失败并保留原文"处理。
    /// </summary>
    internal static IReadOnlyList<string> SplitToSegments(string text)
    {
        var normalized = (text ?? string.Empty).Trim();
        if (normalized.Length == 0)
        {
            return [];
        }

        var limit = Math.Min(
            DocumentTranslationPolicy.MaxBlockCharacters,
            DocumentTranslationPolicy.MaxSegmentCharacters);
        if (normalized.Length <= limit)
        {
            return [normalized];
        }

        var segments = new List<string>();
        var start = 0;
        while (start < normalized.Length)
        {
            var remaining = normalized.Length - start;
            if (remaining <= limit)
            {
                segments.Add(normalized[start..].Trim());
                break;
            }

            var cut = FindCut(normalized, start, limit);
            if (cut <= start)
            {
                return [normalized];
            }

            segments.Add(normalized[start..cut].Trim());
            start = cut;
        }

        segments.RemoveAll(segment => segment.Length == 0);
        return segments.Count == 0 ? [normalized] : segments;
    }

    /// <summary>
    /// 从 start + limit 处往回找最近的句末标点，至少要退到 limit 的一半，
    /// 否则宁可不切（返回 -1，让整块走失败路径）。
    /// </summary>
    private static int FindCut(string text, int start, int limit)
    {
        var floor = start + Math.Max(1, limit / 2);
        var candidate = Math.Min(start + limit - 1, text.Length - 1);
        for (var i = candidate; i > floor; i--)
        {
            if (text[i] is '。' or '！' or '？' or '；' or '\n' or '!' or '?' or ';')
            {
                return i + 1;
            }

            // 英文句点后面必须跟空白，避免在 "et al." 或 "3.14" 处切段。
            if (text[i] == '.' &&
                (i + 1 >= text.Length || char.IsWhiteSpace(text[i + 1])))
            {
                return i + 1;
            }
        }

        // 版面抽取有时抹掉整页标点。只在词间或中日韩字符之间回退切分。
        for (var i = candidate; i > start; i--)
        {
            if (char.IsWhiteSpace(text[i]) || DocumentTextBlockBuilder.IsCjk(text[i])) return i + 1;
        }
        return -1;
    }

    private static string MergeSegments(IReadOnlyList<string> segments)
    {
        if (segments.Count == 1)
        {
            return segments[0].Trim();
        }

        var builder = new StringBuilder();
        foreach (var segment in segments)
        {
            var trimmed = segment.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            if (builder.Length > 0)
            {
                var previous = builder[^1];
                if (!DocumentTextBlockBuilder.IsCjk(previous) &&
                    !DocumentTextBlockBuilder.IsCjk(trimmed[0]))
                {
                    builder.Append(' ');
                }
            }

            builder.Append(trimmed);
        }

        return builder.ToString();
    }

    /// <summary>
    /// 严格按 <see cref="DocumentTranslationPolicy.MinRequestIntervalMs"/> 排队：
    /// 并发槽与时间片一起等，保证任意两次请求的发起间隔不小于配置值（1.8.0 起为 100 ms）。
    /// </summary>
    private async Task WaitForSlotAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            await _slots.WaitAsync(cancellationToken);
            TimeSpan wait;
            lock (_rateLock)
            {
                var now = DateTime.UtcNow;
                if (_nextRequestUtc <= now)
                {
                    _nextRequestUtc = now.AddMilliseconds(
                        DocumentTranslationPolicy.MinRequestIntervalMs);
                    return;
                }

                wait = _nextRequestUtc - now;
            }

            _slots.Release();
            await Task.Delay(wait, cancellationToken);
        }
    }

    /// <summary>线程安全的进度计数：每块开始/结束各推一次状态。</summary>
    private sealed class ProgressTracker
    {
        private readonly object _lock = new();
        private readonly Action<DocumentStatusUpdate> _report;
        private DocumentTranslationProgress _progress;

        public ProgressTracker(
            int total,
            Action<DocumentStatusUpdate> report)
        {
            _progress = new DocumentTranslationProgress(total, 0, 0, 0, 0);
            _report = report;
        }

        public void Begin(DocumentBlock block)
        {
            lock (_lock)
            {
                _progress = _progress with
                {
                    Translating = _progress.Translating + 1
                };
                _report(new DocumentStatusUpdate(block, null, _progress));
            }
        }

        public void FinishSucceeded(
            DocumentBlock block,
            DocumentBlockTranslation result) =>
            Finish(block, result, failed: false, skipped: false);

        public void FinishFailed(
            DocumentBlock block,
            DocumentBlockTranslation result) =>
            Finish(block, result, failed: true, skipped: false);

        public void FinishSkipped(
            DocumentBlock block,
            DocumentBlockTranslation result) =>
            Finish(block, result, failed: false, skipped: true);

        private void Finish(
            DocumentBlock block,
            DocumentBlockTranslation result,
            bool failed,
            bool skipped)
        {
            lock (_lock)
            {
                _progress = _progress with
                {
                    Translating = skipped ? _progress.Translating : Math.Max(0, _progress.Translating - 1),
                    Completed = failed || skipped ? _progress.Completed : _progress.Completed + 1,
                    Failed = failed ? _progress.Failed + 1 : _progress.Failed,
                    Skipped = skipped ? _progress.Skipped + 1 : _progress.Skipped
                };
                _report(new DocumentStatusUpdate(block, result, _progress));
            }
        }
    }
}
