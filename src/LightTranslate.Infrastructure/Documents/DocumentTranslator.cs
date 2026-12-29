using System.Collections.Concurrent;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Translation;
using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.Infrastructure.Documents;

public sealed record DocumentRetry(int Number, int Limit, int DelayMilliseconds, TranslationFailureKind? Reason);

/// <summary>
/// 文档翻译编排：读取 → 逐块翻译 → 回写状态。
///
/// 与 UI 的约定：<see cref="TranslateAsync"/> 永不抛异常，失败一律返回
/// <see cref="DocumentTranslationResult.Failed"/> 并带中文说明；取消时保留已经
/// 翻好的块（返回成功结果），因为用户看到的应该是"停了，但已有的译文还在"。
/// </summary>
public sealed class DocumentTranslator : IDocumentTranslationService
{
    private readonly IReadOnlyList<IDocumentReader> _readers;
    private readonly ITranslationService _translationService;
    private readonly Func<TranslationServiceOptions> _getOptions;

    public DocumentTranslator(
        IReadOnlyList<IDocumentReader> readers,
        ITranslationService translationService,
        TranslationServiceOptions options)
        : this(readers, translationService, () => options)
    {
        ArgumentNullException.ThrowIfNull(options);
    }

    public DocumentTranslator(
        IReadOnlyList<IDocumentReader> readers,
        ITranslationService translationService,
        Func<TranslationServiceOptions> getOptions)
    {
        _readers = readers ?? throw new ArgumentNullException(nameof(readers));
        _translationService = translationService ??
            throw new ArgumentNullException(nameof(translationService));
        _getOptions = getOptions ?? throw new ArgumentNullException(nameof(getOptions));
    }

    /// <summary>最近一次翻译的布局（含未完成/失败的块），供导出与阅读器复用。</summary>
    public DocumentLayout? LastLayout { get; private set; }

    public async Task<DocumentTranslationResult> TranslateAsync(
        string path,
        IProgress<DocumentStatusUpdate>? progress,
        CancellationToken cancellationToken)
    {
        var source = await ReadAsync(path, cancellationToken);
        if (source.Layout is not { } layout) return source;
        return await TranslateSelectionAsync(layout, null, [], progress, cancellationToken);
    }

    /// <summary>只在本机抽取和识别，绝不读取模型配置或发起网络请求。</summary>
    public async Task<DocumentTranslationResult> ReadAsync(
        string path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return DocumentTranslationResult.Failed("没有指定文档路径。");
        }

        var reader = _readers.FirstOrDefault(candidate => candidate.CanRead(path));
        if (reader is null)
        {
            return DocumentTranslationResult.Failed(
                $"不支持这种文档格式：{Path.GetExtension(path)}。");
        }

        DocumentSource source;
        try
        {
            source = await reader.ReadAsync(path, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return DocumentTranslationResult.Failed("文档读取已取消。");
        }
        catch (Exception exception) when (exception is IOException or
            UnauthorizedAccessException or InvalidOperationException or
            NotSupportedException)
        {
            return DocumentTranslationResult.Failed(
                $"读取文档失败：{exception.Message}");
        }

        if (!source.Succeeded || source.Layout is null)
        {
            return DocumentTranslationResult.Failed(
                source.Message.Length > 0 ? source.Message : "读取文档失败。");
        }

        // 页眉 / 页脚 / 页码在翻译前标记为跳过：不发送请求，导出/阅读器里保留原文。
        var layout = DocumentDecorationPolicy.Apply(source.Layout);
        var decorationCount = layout.Blocks.Count(
            DocumentDecorationPolicy.IsDecorationSkip);
        if (decorationCount > 0)
        {
            layout = layout with
            {
                Warnings =
                [
                    .. layout.Warnings,
                    $"已跳过 {decorationCount} 个页眉/页脚/页码块（不翻译）。"
                ]
            };
        }

        return DocumentTranslationResult.Ok(layout);
    }

    /// <summary>在现有版面上工作，避免重读 PDF。显式选段不会把其余正文发给模型。</summary>
    public Task<DocumentTranslationResult> TranslateSelectionAsync(
        DocumentLayout layout,
        IReadOnlySet<string>? selectedIds,
        IReadOnlyList<GlossaryEntry> terms,
        IProgress<DocumentStatusUpdate>? progress,
        CancellationToken cancellationToken,
        IProgress<string>? preview = null) =>
        TranslateSelectionAsync(layout,selectedIds,terms,progress,cancellationToken,preview,null);

    public async Task<DocumentTranslationResult> TranslateSelectionAsync(
        DocumentLayout layout,
        IReadOnlySet<string>? selectedIds,
        IReadOnlyList<GlossaryEntry> terms,
        IProgress<DocumentStatusUpdate>? progress,
        CancellationToken cancellationToken,
        IProgress<string>? preview,
        IProgress<DocumentRetry>? retry)
    {
        LastLayout = layout;
        var title = layout.Title;
        if (selectedIds is not null && (string.IsNullOrEmpty(layout.SourcePath) ||
            title == Path.GetFileNameWithoutExtension(layout.SourcePath)))
        {
            // 没有正文标题时，文件名、粘贴草稿名都只在本机显示。
            title = string.Empty;
        }
        var contexts = DocumentSectionContextPolicy.Build(layout with { Title = title });
        var blocks = layout.Blocks
            .Where(block => selectedIds is null ||
                (selectedIds.Contains(block.Id) && ReadingGuide.CanTranslate(block)))
            .OrderBy(block => block.ReadingOrder)
            .ToArray();

        if (blocks.Length == 0) return DocumentTranslationResult.Ok(layout);
        var results = new CompletedBlocks(progress);
        var translator = new DocumentBlockTranslator(
            _translationService,
            _getOptions(),
            title,
            contexts,
            terms.ToArray())
        {
            StatusSink = results,
            PreviewSink = blocks.Length == 1 ? preview : null,
            RetrySink = blocks.Length == 1 ? retry : null
        };

        IReadOnlyList<DocumentBlockTranslationOutcome> outcomes;
        try
        {
            outcomes = await translator.TranslateBlocksAsync(
                blocks,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // 取消后已完成的块保留译文；这里返回成功结果，让 UI 展示半成品。
            var partial = results.Merge(layout);
            LastLayout = partial;
            return new DocumentTranslationResult(true, partial, "已停止，完成的译文已保留。");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            var partial = results.Merge(layout);
            LastLayout = partial;
            return new DocumentTranslationResult(true, partial, "翻译中断，已保留完成的译文。");
        }

        var final = results.Merge(layout);
        LastLayout = final;
        var failed = outcomes.Count(outcome => !outcome.Result.Succeeded &&
            outcome.Block.Status == DocumentBlockStatus.Failed);
        if (failed == 0)
        {
            return DocumentTranslationResult.Ok(final);
        }

        // 部分失败仍然是"可用结果"：布局带着失败块的原文返回，说明放在 Message 里。
        return new DocumentTranslationResult(
            true,
            final,
            $"有 {failed} 段翻译失败，已保留原有内容，可单独重试。");
    }

    // 必须同步截获最终结果。Progress<T> 的 UI 回调可能晚于取消和任务结束。
    private sealed class CompletedBlocks(IProgress<DocumentStatusUpdate>? downstream)
        : IProgress<DocumentStatusUpdate>
    {
        private readonly ConcurrentDictionary<string, DocumentBlock> _completed = new();

        public void Report(DocumentStatusUpdate value)
        {
            if (value.Result is not null) _completed[value.Block.Id] = value.Block;
            downstream?.Report(value);
        }

        public DocumentLayout Merge(DocumentLayout original) => original with
        {
            Blocks = original.Blocks.Select(block =>
            {
                if (!_completed.TryGetValue(block.Id, out var updated)) return block;
                return updated.Status == DocumentBlockStatus.Failed &&
                    !string.IsNullOrWhiteSpace(block.Translation)
                    ? block with { FailureMessage = updated.FailureMessage }
                    : updated;
            }).ToArray()
        };
    }

    public async Task<DocumentBlockTranslation> RetranslateBlockAsync(
        DocumentBlock block,
        string documentTitle,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(block);
        // 重译同样带上文档标题上下文，保证与首轮译文的术语/语气一致。
        var translator = new DocumentBlockTranslator(
            _translationService,
            _getOptions(),
            documentTitle);
        try
        {
            return await translator.TranslateBlockAsync(block, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return DocumentBlockTranslation.Failed(block.Id, "重译已取消。");
        }
    }
}
