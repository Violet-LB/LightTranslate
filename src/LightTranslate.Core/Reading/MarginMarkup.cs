using System.Buffers.Binary;
using System.Text.Json.Serialization;

namespace LightTranslate.Core.Reading;

public enum MarginColor { Auto, Amber, Coral, Teal, Blue, Violet }
public enum MarginSymbol { None, Star, Question, Check }

/// <summary>未动笔时只存一份图片。圈画后保留底图和可编辑笔迹。空白纸的底图为空。</summary>
public sealed record MarginPicture(Guid Id, byte[] Preview, string Caption = "")
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? Original { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? Strokes { get; init; }

    [JsonIgnore]
    public byte[]? Background => Strokes is null ? Preview : Original;
    [JsonIgnore]
    public long Size => Preview.LongLength + (Original?.LongLength ?? 0) + (Strokes?.LongLength ?? 0);

    public const int MaxPngBytes = 4 * 1024 * 1024;
    public const int MaxStrokeBytes = 1024 * 1024;
    public const int MaxCaption = 180;
    public const int MaxSide = 2048;

    public bool IsValid() => Id != Guid.Empty && IsNotePng(Preview) &&
        Caption is { Length: <= MaxCaption } && (Strokes is null ? Original is null :
            Strokes.Length is > 0 and <= MaxStrokeBytes && (Original is null || IsNotePng(Original)));

    // 自动保存频繁调用，仅检查 PNG 容器与像素边界。解码和导出时再完整读取图片。
    private static bool IsNotePng(byte[]? bytes)
    {
        if (bytes is not { Length: >= 45 and <= MaxPngBytes }) return false;
        ReadOnlySpan<byte> png = bytes;
        return png[0] == 137 && png[1..8].SequenceEqual("PNG\r\n\u001a\n"u8) &&
            png[12..16].SequenceEqual("IHDR"u8) && png[^8..^4].SequenceEqual("IEND"u8) &&
            BinaryPrimitives.ReadUInt32BigEndian(png[16..]) is > 0 and <= MaxSide &&
            BinaryPrimitives.ReadUInt32BigEndian(png[20..]) is > 0 and <= MaxSide;
    }
}

/// <summary>段落和选区使用同一种页边笔记。与原文、模型输入和原页截图分开保存。</summary>
public sealed record MarginMarkup
{
    public MarginColor Color { get; init; }
    public MarginSymbol Symbol { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UnderlineOnly { get; init; }
    public IReadOnlyList<MarginPicture> Pictures { get; init; } = [];

    public const int MaxPictures = 8;
    public const long MaxBookBytes = 32L * 1024 * 1024;
    [JsonIgnore]
    public long Size => Pictures.Sum(p => p.Size);
    [JsonIgnore]
    public bool IsEmpty => Color == MarginColor.Auto && Symbol == MarginSymbol.None && !UnderlineOnly && Pictures.Count == 0;
    [JsonIgnore]
    public string Description => string.Join(" · ", new[] { Label(Symbol), Label(Color), UnderlineOnly ? "下划线" : "" }
        .Where(s => s.Length > 0));
    [JsonIgnore]
    public string SearchText => Description + " " + string.Join(" ", Pictures.Select(p => p.Caption));

    public MarginMarkup? WithoutPictures() => Color == MarginColor.Auto && Symbol == MarginSymbol.None && !UnderlineOnly
        ? null : this with { Pictures = [] };

    public static string Label(MarginColor color) => color switch
    {
        MarginColor.Amber => "琥珀",
        MarginColor.Coral => "珊瑚",
        MarginColor.Teal => "青绿",
        MarginColor.Blue => "湖蓝",
        MarginColor.Violet => "藤紫",
        _ => ""
    };

    public static string Label(MarginSymbol symbol) => symbol switch
    {
        MarginSymbol.Star => "重点",
        MarginSymbol.Question => "疑问",
        MarginSymbol.Check => "已核对",
        _ => ""
    };

    public bool IsValid() => Enum.IsDefined(Color) && Enum.IsDefined(Symbol) &&
        Pictures is { Count: <= MaxPictures } && Pictures.All(p => p?.IsValid() == true) &&
        Pictures.DistinctBy(p => p.Id).Count() == Pictures.Count;

    public static IEnumerable<MarginMarkup> From(ReadingSnapshot book) =>
        book.Notes.Select(n => n.Markup).Concat(book.Annotations.Select(a => a.Markup))
            .Concat(book.Previous.Select(p => p.Note?.Markup)).OfType<MarginMarkup>();

    public static bool FitsBook(ReadingSnapshot book) =>
        From(book).All(m => m.IsValid()) && From(book).Sum(m => m.Size) <= MaxBookBytes;

    // 旧版会忽略未知 JSON 字段，重新保存时便丢掉图片和笔迹。仅新内容要求新版读取器。
    public static int StorageVersion(ReadingSnapshot book) => From(book).Any(mark => !mark.IsEmpty) ? 2 : 1;
}
