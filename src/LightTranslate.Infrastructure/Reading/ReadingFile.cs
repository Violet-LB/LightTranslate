using System.Security.Cryptography;
using System.Text.Json;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Storage;

namespace LightTranslate.Infrastructure.Reading;

/// <summary>显式保存的研读文件。包含笔记图片和笔迹，不附带原 PDF 或应用配置。</summary>
public static class ReadingFile
{
    public const string Extension = ".qyread";
    private const int MaxBytes = 96 * 1024 * 1024;
    private static readonly byte[] Entropy = "LightTranslate.Reading.v1"u8.ToArray();
    private static readonly JsonSerializerOptions Format = new()
    {
        IgnoreReadOnlyProperties = true
    };

    public static async Task<string> DigestAsync(string path, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
    }

    public static async Task SaveAsync(string path, ReadingSnapshot snapshot, CancellationToken token)
    {
        if (!IsReadingFile(path)) throw new InvalidDataException("研读文件须使用 .qyread 扩展名。");
        if (!IsValid(snapshot)) throw new InvalidDataException("研读数据不完整。");
        var protectedBytes = await Task.Run(() =>
        {
            var stored = snapshot with { Version = MarginMarkup.StorageVersion(snapshot) };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(stored, Format);
            try
            {
                if (bytes.Length > MaxBytes)
                    throw new InvalidDataException("文档过大，请改为导出 Markdown。");
                return ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        await StorageFile.WriteAllBytesAsync(path, protectedBytes, token).ConfigureAwait(false);
    }

    public static async Task<ReadingSnapshot> LoadAsync(string path, CancellationToken token)
    {
        if (!IsReadingFile(path)) throw new InvalidDataException("文件格式不支持。");
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length is < 1 or > MaxBytes + 65536)
            throw new InvalidDataException("研读文件为空或超过大小限制。");
        var bytes = new byte[(int)input.Length];
        await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var clear = ProtectedData.Unprotect(bytes, Entropy, DataProtectionScope.CurrentUser);
            try
            {
                var snapshot = JsonSerializer.Deserialize<ReadingSnapshot>(clear, Format);
                if (snapshot is null || !IsValid(snapshot))
                    throw new InvalidDataException("研读文件版本不兼容或数据不完整。");
                return snapshot;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(clear);
            }
        }, token).ConfigureAwait(false);
    }

    public static bool IsReadingFile(string path) =>
        string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase);

    internal static bool IsValid(ReadingSnapshot s)
    {
        if (s.Version is not (1 or 2) || s.Layout?.Blocks is not { Count: > 0 } ||
            s.Layout.Pages is null || s.Layout.Warnings is null || s.Layout.SourcePath is null ||
            s.Layout.Title is null || s.Notes is null || s.Revised is null || s.Flagged is null ||
            s.Glossary is null || s.Glossary.Count > 100 || !Enum.IsDefined(s.Mode) ||
            s.Appearance is null || !Enum.IsDefined(s.Appearance.Paper) || s.Appearance.Spacing is < -1 or > 1 ||
            !Enum.IsDefined(s.Layout.Kind) || s.Scale is < 0.8 or > 2.0) return false;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var block in s.Layout.Blocks)
            if (block is null || string.IsNullOrEmpty(block.Id) || !ids.Add(block.Id) ||
                block.Text is null || block.Spans is null || block.Status == DocumentBlockStatus.Translating)
                return false;

        if (s.LeftMargins==null || s.ExpandedMargins==null || !Enum.IsDefined(s.Appearance.MarginSides)) return false;
        if (s.Previous == null || s.Previous.Any(p=>p==null || p.Id==null || p.Source==null || p.Translation==null ||
                p.Draft==null || p.Page<1 || p.Page>s.Layout.PageCount) || s.MarginPositions == null || s.MarginPositions.Any(pair => !double.IsFinite(pair.Value) || pair.Value is < 0 or > 1) ||
            s.Annotations is null || s.Annotations.Select(n => n?.Id).Distinct().Count() != s.Annotations.Count ||
            s.Annotations.Any(n => n is null || n.Id == Guid.Empty ||
                n.Page < 1 || n.Page > s.Layout.PageCount || n.Bounds.IsEmpty || !Enum.IsDefined(n.Kind) ||
                n.TextLines != null && n.TextLines.Any(line => line.IsEmpty || !n.Bounds.Contains(line)) ||
                n.Image is not { Length: > 0 } || n.Comment is null || n.Label is null || n.MarginTranslation is null || n.Quote is null)) return false;
        return s.Notes.All(n => n is not null && ids.Contains(n.BlockId) &&
                   n.Comment is not null && n.Analysis is not null && n.Excerpt is not null &&
                   n.RelatedBlockId is not null && (n.RelatedBlockId == "" || ids.Contains(n.RelatedBlockId)) &&
                   (n.OtherPaper is null || n.OtherPaper is
                       { Title: not null, Original: not null, Translation: not null, FileName: not null,
                         BlockId: not null, Paragraph: > 0, PdfPage: >= 0 } evidence &&
                        Path.GetFileName(evidence.FileName) == evidence.FileName) &&
                   ReadingNote.Categories.Contains(n.Category)) &&
               s.Notes.Select(n => n.BlockId).Distinct().Count() == s.Notes.Count &&
               s.Revised.All(ids.Contains) && s.Flagged.Count <= ids.Count && s.Flagged.All(ids.Contains) &&
               MarginMarkup.FitsBook(s) &&
               s.Glossary.All(g => g?.Source is not null && g.Target is not null &&
                   GlossaryEntry.TryCreate(g.Source, g.Target, out _));
    }
}
