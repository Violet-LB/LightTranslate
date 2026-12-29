namespace LightTranslate.Core.Documents;

using LightTranslate.Core.Translation;

/// <summary>
/// 并发、限速与重试档位。
///
/// 1.8.0 首次上线时取的是"并发 2 + 300 ms 间隔 + 重试 1 次"的保守值，真实论文实测
/// （148 块）慢到不可用：并发 2 把总时长钉死在"块数 ÷ 2 × 单请求耗时"，
/// 而单请求 3–10 秒时就是十几分钟；服务端偶发 5xx 时只重试一次就整块放弃，
/// 用户只能逐段点"重试此段"。
///
/// 现在的取值对齐上游实测用法（BabelDOC 默认线程池 = QPS = 5、pdf2zh 默认 16 线程）：
/// 并发 6 + 100 ms 间隔，并配一条"按失败类型分级 + 指数退避"的重试策略。
/// </summary>
public static class DocumentTranslationPolicy
{
    /// <summary>
    /// 同时进行的块请求数。取 6：上游 pdf2zh 默认 16 线程、BabelDOC 默认 5，
    /// 6 既能明显缩短长文档总时长，又不至于把便宜额度的小模型打到 429。
    /// </summary>
    public const int MaxConcurrency = 6;

    /// <summary>两次请求之间的最小间隔（毫秒）。</summary>
    public const int MinRequestIntervalMs = 100;

    /// <summary>可重试失败的最大重试次数（不含首次）。</summary>
    public const int MaxRetries = 3;

    /// <summary>
    /// 第一次重试前的等待（毫秒）。之后按 <see cref="RetryBackoffFactor"/> 指数增长：
    /// 800 ms → 2.4 s → 7.2 s，再乘 0.8–1.2 的抖动，避免多个块同时重试再次打死服务端。
    /// </summary>
    public const int RetryDelayMs = 800;

    /// <summary>重试退避的指数因子。</summary>
    public const double RetryBackoffFactor = 3.0;

    /// <summary>
    /// 服务端明确限流（HTTP 429）时的首次退避（毫秒）。比 5xx 更狠：
    /// 429 是"你发太快了"，立刻重试只会继续被拒。
    /// </summary>
    public const int RateLimitedRetryDelayMs = 2000;

    /// <summary>单次重试等待的上限（毫秒），防止退避无限增长。</summary>
    public const int MaxRetryDelayMs = 15000;

    /// <summary>单个块的长度上限；超过则按句边界切分后再翻译。</summary>
    public const int MaxBlockCharacters = 6000;

    /// <summary>
    /// 短于此长度的块可以与相邻短块合并成一次请求（减少请求数）。
    /// 合并后按编号标记拆回；任何一段拆不出来就整组回退为逐块翻译。
    /// </summary>
    public const int MinBlockCharacters = 40;

    /// <summary>一次合并请求最多包含的短块数。</summary>
    public const int MaxCoalescedBlocks = 8;

    /// <summary>合并请求的总长度上限；超过就少合几块。</summary>
    public const int MaxCoalescedCharacters = 2400;

    /// <summary>单项文本长度上限（服务层的段落限制是 8192）。</summary>
    public const int MaxSegmentCharacters = 8000;

    /// <summary>进度推送节流（毫秒），避免 UI 被逐块刷新打满。</summary>
    public const int ProgressThrottleMs = 120;

    /// <summary>
    /// 该失败类型是否值得重试。鉴权、计费、未配置这类错误重试多少次都一样，
    /// 只会白白拖长时间并让用户以为"在跑"。
    /// </summary>
    public static bool IsRetryable(TranslationFailureKind kind) => kind switch
    {
        // 服务端过载 / 限流 / 网络抖动 / 超时 / 流被中断：都是瞬时的，值得退避后重试。
        TranslationFailureKind.ServiceUnavailable => true,
        TranslationFailureKind.RateLimited => true,
        TranslationFailureKind.NetworkUnavailable => true,
        TranslationFailureKind.TlsFailure => true,
        TranslationFailureKind.Timeout => true,
        TranslationFailureKind.StreamInterrupted => true,
        // 配置类与内容类错误重试没有意义。
        _ => false
    };

    /// <summary>
    /// 第 <paramref name="attempt"/> 次重试前的等待毫秒数（attempt 从 0 计，0 表示首次重试）。
    /// </summary>
    public static int RetryDelayFor(TranslationFailureKind kind, int attempt)
    {
        var baseDelay = kind == TranslationFailureKind.RateLimited
            ? RateLimitedRetryDelayMs
            : RetryDelayMs;
        var growth = Math.Pow(RetryBackoffFactor, Math.Max(0, attempt));
        var delay = baseDelay * growth;
        if (delay > MaxRetryDelayMs)
        {
            delay = MaxRetryDelayMs;
        }

        // 抖动：0.8–1.2 倍，避免同批失败一起重试。
        var jitter = 0.8 + (Random.Shared.NextDouble() * 0.4);
        return Math.Max(50, (int)Math.Round(delay * jitter));
    }
}
