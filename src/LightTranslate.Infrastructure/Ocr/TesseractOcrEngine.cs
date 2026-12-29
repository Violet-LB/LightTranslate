using System.Security.Cryptography;
using LightTranslate.Core.Ocr;
using LightTranslate.Core.Reading;
using Tesseract;

namespace LightTranslate.Infrastructure.Ocr;

public sealed class TesseractOcrEngine : IOcrEngine, IDisposable
{
    /// <summary>临时 tessdata 的复制与替换必须串行，多个引擎可能同时初始化。</summary>
    private static readonly object AsciiFallbackLock = new();

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TesseractEngine? _engine;

    public TesseractOcrEngine(string tessdataPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tessdataPath);
        var trainedData = Path.Combine(
            tessdataPath,
            "eng.traineddata");
        if (!File.Exists(trainedData))
        {
            StatusDescription =
                "Tesseract 不可用（缺少 eng.traineddata）";
            return;
        }

        if (TryCreateEngine(tessdataPath, out var engine))
        {
            _engine = engine;
            StatusDescription = "Tesseract 5 · English";
            return;
        }

        // Tesseract 5 的 .NET 包装把 datapath 按 ANSI 传给原生库，安装/开发路径
        // 里出现中文等非 ASCII 字符时初始化会失败。字体数据不是用户内容，
        // 这里退回到 ASCII 的临时目录再试一次；仍失败才报告不可用。
        if (HasNonAsciiPath(tessdataPath) &&
            TryPrepareAsciiTessdata(trainedData) is { } asciiDirectory &&
            TryCreateEngine(asciiDirectory, out engine))
        {
            _engine = engine;
            StatusDescription = "Tesseract 5 · English";
            return;
        }

        StatusDescription =
            "Tesseract 不可用（本地运行库加载失败）";
    }

    private static bool TryCreateEngine(
        string tessdataPath,
        out TesseractEngine? engine)
    {
        try
        {
            engine = new TesseractEngine(
                tessdataPath,
                "eng",
                EngineMode.LstmOnly);
            return true;
        }
        catch (Exception)
        {
            engine = null;
            return false;
        }
    }

    private static bool HasNonAsciiPath(string path) =>
        path.Any(character => character > 0x7F);

    /// <summary>
    /// 把 eng.traineddata 复制到纯 ASCII 的临时目录并返回该目录。
    /// 复制失败（磁盘、权限、路径过长）时返回 null，由调用方报告不可用。
    /// </summary>
    private static string? TryPrepareAsciiTessdata(string trainedData)
    {
        try
        {
            lock (AsciiFallbackLock)
            {
                var directory = Path.Combine(
                    Path.GetTempPath(),
                    "LightTranslate",
                    "tessdata");
                Directory.CreateDirectory(directory);
                var target = Path.Combine(
                    directory,
                    "eng.traineddata");
                var sourceLength = new FileInfo(trainedData).Length;
                var targetFile = new FileInfo(target);
                if (!targetFile.Exists ||
                    targetFile.Length != sourceLength)
                {
                    File.Copy(trainedData, target, overwrite: true);
                }

                // 中文用户名或便携版也可能把 TEMP 指向非 ASCII 目录。
                // 优先传相对路径，不改动进程的工作目录。
                var relative = Path.GetRelativePath(Environment.CurrentDirectory, directory);
                return HasNonAsciiPath(directory) && !HasNonAsciiPath(relative)
                    ? relative
                    : directory;
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    public OcrEngineKind Kind => OcrEngineKind.Tesseract;

    public bool IsAvailable => _engine is not null;

    public string StatusDescription { get; } =
        "Tesseract 不可用";

    public async Task<string> RecognizeAsync(
        OcrImage image,
        CancellationToken cancellationToken)
    {
        if (_engine is null)
        {
            throw new InvalidOperationException("Tesseract OCR 不可用。");
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(
                () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var bytes = image.PngBytes.ToArray();
                    try
                    {
                        using var pix = Pix.LoadFromMemory(bytes);
                        using var page = _engine.Process(
                            pix,
                            PageSegMode.Auto);
                        cancellationToken.ThrowIfCancellationRequested();
                        var text = page.GetText();

                        // GetText is the expensive part, so a cancellation that
                        // lands while it runs must still be observed. Otherwise
                        // the caller receives a successful result for an
                        // operation the user already cancelled.
                        cancellationToken.ThrowIfCancellationRequested();
                        return text;
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(bytes);
                    }
                },
                cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    // 仅在图中缺少可选文字时调用。采用独立实例，避免大图识别阻塞用户的全局框选。
    public static DiagramLabel[] ReadDiagramLabels(byte[] png, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (png.Length is 0 or > 12 * 1024 * 1024) return [];
        using var reader = new TesseractOcrEngine(Path.Combine(AppContext.BaseDirectory, "tessdata"));
        if (reader._engine == null) return [];
        using var pix = Pix.LoadFromMemory(png);
        using var page = reader._engine.Process(pix, PageSegMode.SparseText);
        using var iterator = page.GetIterator();
        var found = new List<DiagramLabel>();
        const PageIteratorLevel level = PageIteratorLevel.TextLine;
        iterator.Begin();
        do
        {
            token.ThrowIfCancellationRequested();
            if (iterator.GetConfidence(level) < 55 || !iterator.TryGetBoundingBox(level, out var area)) continue;
            var text = iterator.GetText(level)?.Trim();
            if (string.IsNullOrEmpty(text) || text.Length > 88 || text.Count(char.IsAsciiLetter) < 2) continue;
            var rect = new Core.Geometry.ScreenRect(area.X1 / (double)pix.Width, area.Y1 / (double)pix.Height,
                area.Width / (double)pix.Width, area.Height / (double)pix.Height);
            found.Add(new(0, text, rect, true));
        }
        while (found.Count < 160 && iterator.Next(level));
        return DiagramLabel.Renumber(found);
    }

    public void Dispose()
    {
        _engine?.Dispose();
        _gate.Dispose();
    }
}
