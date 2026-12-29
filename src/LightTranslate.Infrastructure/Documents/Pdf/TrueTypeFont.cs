using System.Buffers.Binary;
using System.Text;

namespace LightTranslate.Infrastructure.Documents.Pdf;

/// <summary>
/// 中文字体的加载结果。找不到任何可用字体时 <see cref="Font"/> 为 null，
/// <see cref="Message"/> 是可直接展示的中文降级说明。
/// </summary>
public readonly record struct TrueTypeFontLoadResult(
    TrueTypeFont? Font,
    string Message);

/// <summary>
/// 一个已解析的 TrueType face：字符 → 字形、字形 → 度量、以及子集化输出。
///
/// 只支持 glyf 轮廓（TrueType）。Windows 的 msyh / simsun / Deng 都是 TrueType；
/// CFF/OTF 需要另一套 charstring 解析，这里显式拒绝（<see cref="NotSupportedException"/>），
/// 而不是产出一个装不进 PDF 的坏文件。TTC 自行解析 ttcf 头并挑第一个可用的 face。
/// </summary>
public sealed class TrueTypeFont
{
    private const uint TtcTag = 0x74746366;
    private const uint TrueTypeTag = 0x00010000;
    private const uint TrueTypeAppleTag = 0x74727565;
    private const uint CffTag = 0x4F54544F;

    /// <summary>首选字体：微软雅黑（Windows 10/11 简体中文环境必备）。</summary>
    public static readonly IReadOnlyList<string> DefaultCandidates =
    [
        @"C:\Windows\Fonts\msyh.ttc",
        @"C:\Windows\Fonts\msyh.ttf",
        @"C:\Windows\Fonts\simsun.ttc",
        @"C:\Windows\Fonts\Deng.ttf",
        @"C:\Windows\Fonts\simhei.ttf",
        @"C:\Windows\Fonts\msyhl.ttc"
    ];

    private readonly Dictionary<uint, ushort> _charToGlyph = [];
    private readonly List<string> _warnings = [];
    private readonly byte[]?[] _glyphData;
    private readonly byte[]? _name;
    private readonly ushort[] _advanceWidths;
    private readonly short[] _leftSideBearings;
    private readonly CmapSubtable _cmapSelector;

    private TrueTypeFont(
        string path,
        int faceIndex,
        string familyName,
        string fullName,
        bool bold,
        bool italic,
        ushort unitsPerEm,
        short xMin,
        short yMin,
        short xMax,
        short yMax,
        int glyphCount,
        int numberOfHMetrics,
        byte[] head,
        byte[] hhea,
        byte[] maxp,
        byte[] hmtx,
        byte[]? name,
        IReadOnlyList<byte[]?> glyphData,
        ushort[] advanceWidths,
        short[] leftSideBearings,
        CmapSubtable cmapSelector,
        IReadOnlyList<string> tableTags)
    {
        Path = path;
        FaceIndex = faceIndex;
        FamilyName = familyName;
        FullName = fullName;
        Bold = bold;
        Italic = italic;
        UnitsPerEm = unitsPerEm;
        XMin = xMin;
        YMin = yMin;
        XMax = xMax;
        YMax = yMax;
        GlyphCount = glyphCount;
        NumberOfHMetrics = numberOfHMetrics;
        _headTemplate = head;
        _hhea = hhea;
        _maxp = maxp;
        _hmtx = hmtx;
        _name = name;
        _glyphData = [.. glyphData];
        _advanceWidths = advanceWidths;
        _leftSideBearings = leftSideBearings;
        _cmapSelector = cmapSelector;
        TableTags = tableTags;
    }

    public string Path { get; }

    public int FaceIndex { get; }

    public string FamilyName { get; }

    public string FullName { get; }

    public bool Bold { get; }

    public bool Italic { get; }

    public ushort UnitsPerEm { get; }

    public short XMin { get; }

    public short YMin { get; }

    public short XMax { get; }

    public short YMax { get; }

    public int GlyphCount { get; }

    public int NumberOfHMetrics { get; }

    public IReadOnlyList<string> TableTags { get; }

    /// <summary>解析过程中发现的、不影响可用性的问题。</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    private readonly byte[] _headTemplate;

    private readonly byte[] _hhea;

    private readonly byte[] _maxp;

    private readonly byte[] _hmtx;

    /// <summary>
    /// 按候选顺序加载第一个可用字体；一个都没有时返回 null 字体 + 中文说明。
    /// 是否降级到纯拉丁字体由调用方决定，这里绝不静默糊过去。
    /// </summary>
    public static TrueTypeFontLoadResult LoadDefault() =>
        LoadCandidates(DefaultCandidates);

    /// <summary>按给定候选路径顺序加载。</summary>
    public static TrueTypeFontLoadResult LoadCandidates(
        IReadOnlyList<string> candidates)
    {
        var tried = new List<string>();
        foreach (var candidate in candidates)
        {
            if (!File.Exists(candidate))
            {
                continue;
            }

            try
            {
                var font = Load(candidate);
                var faceNote = font.FaceIndex > 0
                    ? $"，第 {font.FaceIndex + 1} 个 face"
                    : string.Empty;
                return new TrueTypeFontLoadResult(
                    font,
                    $"已嵌入中文字体 {font.FamilyName}"
                    + $"（{System.IO.Path.GetFileName(candidate)}{faceNote}）。");
            }
            catch (Exception exception) when (exception is IOException or
                InvalidDataException or UnauthorizedAccessException or
                NotSupportedException or ArgumentException)
            {
                tried.Add(
                    $"{System.IO.Path.GetFileName(candidate)}：{exception.Message}");
            }
        }

        var detail = tried.Count == 0
            ? "候选字体文件都不存在"
            : string.Join("；", tried);
        return new TrueTypeFontLoadResult(
            null,
            $"未能嵌入中文字体（{detail}），中文可能显示缺字。");
    }

    /// <summary>加载 .ttf 或 .ttc。TTC 遍历所有 face，返回第一个可用的。</summary>
    public static TrueTypeFont Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 12)
        {
            throw new InvalidDataException("文件太小");
        }

        var faceOffsets = ReadFaceOffsets(bytes);
        Exception? lastError = null;
        for (var i = 0; i < faceOffsets.Count; i++)
        {
            try
            {
                return ParseFace(path, bytes, faceOffsets[i], i);
            }
            catch (Exception exception) when (exception is InvalidDataException or
                NotSupportedException or ArgumentOutOfRangeException or
                ArgumentException)
            {
                lastError = exception;
            }
        }

        throw new InvalidDataException(
            lastError is null
                ? "字体集合里没有可用的 face"
                : $"没有可用的 face：{lastError.Message}");
    }

    /// <summary>字符 → 字形号；找不到返回 0（.notdef）。</summary>
    /// <summary>字体是否覆盖该 Unicode 码点（缺字形时 PdfPig 的 AddText 会直接抛异常）。</summary>
    public bool HasGlyph(int codePoint) =>
        codePoint >= 0 && GlyphId((uint)codePoint) != 0;

    public ushort GlyphId(uint codePoint)
    {
        if (_charToGlyph.TryGetValue(codePoint, out var cached))
        {
            return cached;
        }

        var glyph = _cmapSelector.Map(codePoint, GlyphCount);
        _charToGlyph[codePoint] = glyph;
        return glyph;
    }

    /// <summary>字形宽度（PDF 文本空间单位，1/1000 em）。</summary>
    public double AdvanceWidth(ushort glyphId) =>
        GetAdvanceUnits(glyphId) * 1000.0 / UnitsPerEm;

    /// <summary>文本宽度（PDF 点）。用真实字形宽度，中英混排才能正确换行。</summary>
    public double MeasureWidth(string text, double fontSize)
    {
        if (string.IsNullOrEmpty(text) || fontSize <= 0)
        {
            return 0;
        }

        double units = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            units += GetAdvanceUnits(GlyphId((uint)rune.Value));
        }

        return units * fontSize / UnitsPerEm;
    }

    /// <summary>
    /// 按宽度贪心折行：CJK 可任意断行，西文只在空格/连字符处断，超宽单词硬切。
    /// </summary>
    public IReadOnlyList<string> WrapText(
        string text,
        double fontSize,
        double maxWidth)
    {
        var lines = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return lines;
        }

        foreach (var paragraph in text
                     .Replace("\r\n", "\n", StringComparison.Ordinal)
                     .Replace('\r', '\n')
                     .Split('\n'))
        {
            var trimmed = paragraph.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            if (maxWidth <= 0 || MeasureWidth(trimmed, fontSize) <= maxWidth)
            {
                lines.Add(trimmed);
                continue;
            }

            var current = new StringBuilder();
            var currentWidth = 0.0;
            var lastBreak = -1;
            foreach (var rune in trimmed.EnumerateRunes())
            {
                var value = rune.Value;
                var width = GetAdvanceUnits(GlyphId((uint)value)) *
                    fontSize / UnitsPerEm;
                if (current.Length > 0 && currentWidth + width > maxWidth)
                {
                    if (lastBreak > 0 && lastBreak < current.Length)
                    {
                        lines.Add(current.ToString(0, lastBreak).TrimEnd());
                        var rest = current.ToString(
                            lastBreak,
                            current.Length - lastBreak).TrimStart();
                        current.Clear().Append(rest);
                        currentWidth = MeasureWidth(rest, fontSize);
                    }
                    else
                    {
                        lines.Add(current.ToString());
                        current.Clear();
                        currentWidth = 0;
                    }

                    lastBreak = -1;
                }

                current.Append(char.ConvertFromUtf32(value));
                currentWidth += width;
                if (IsBreakable(value))
                {
                    lastBreak = current.Length;
                }
            }

            if (current.Length > 0)
            {
                var tail = current.ToString().TrimEnd();
                if (tail.Length > 0)
                {
                    lines.Add(tail);
                }
            }
        }

        return lines;
    }

    /// <summary>
    /// 生成子集字体（PDF 的 FontFile2）。<paramref name="glyphIds"/> 是需要的原始
    /// 字形号，返回值里带原始字形号 → 子集字形号的映射。
    /// </summary>
    public TrueTypeSubset BuildSubset(IEnumerable<ushort> glyphIds)
    {
        var wanted = new SortedSet<ushort> { 0 };
        foreach (var glyphId in glyphIds)
        {
            if (glyphId < GlyphCount)
            {
                wanted.Add(glyphId);
            }
        }

        // 复合字形引用的部件必须一起进来，否则轮廓是缺的；部件自己也可能复合，
        // 所以要一直展开到闭包。
        var queue = new Queue<ushort>(wanted);
        while (queue.Count > 0)
        {
            var glyphId = queue.Dequeue();
            foreach (var component in ReadComponents(glyphId))
            {
                if (component < GlyphCount && wanted.Add(component))
                {
                    queue.Enqueue(component);
                }
            }
        }

        var original = wanted.ToArray();
        var newIds = new ushort[GlyphCount];
        for (var i = 0; i < original.Length; i++)
        {
            newIds[original[i]] = (ushort)i;
        }

        var (glyf, offsets, metrics) = BuildGlyf(original, newIds);
        var head = (byte[])[.. _headTemplate];
        var loca = BuildLoca(offsets, head);
        var hmtx = BuildHmtx(original);
        // maxp.numGlyphs 必须改成子集字形数：消费端（含 PdfPig）用它决定 loca
        // 读多少个条目，沿用源字体的三万多就会读越界。
        var maxp = BuildMaxp(original.Length, metrics);
        var fontFile = Assemble(glyf, loca, hmtx, head, maxp);
        return new TrueTypeSubset(
            original,
            newIds,
            fontFile,
            ToUnicodeMap(original, newIds));
    }

    private static bool IsBreakable(int codePoint) =>
        codePoint is ' ' or '-' or '/' or ',' or ';' or ')' or ']' ||
        (codePoint >= 0x2E80 && codePoint <= 0x9FFF) ||
        (codePoint >= 0xFF00 && codePoint <= 0xFFEF);

    private IReadOnlyDictionary<ushort, int> ToUnicodeMap(
        ushort[] original,
        ushort[] newIds)
    {
        var map = new Dictionary<ushort, int>();
        foreach (var pair in _charToGlyph)
        {
            if (pair.Value == 0 || pair.Key > 0xFFFF)
            {
                continue;
            }

            var subsetId = newIds[pair.Value];
            if (subsetId == 0 || map.ContainsKey(subsetId))
            {
                continue;
            }

            map[subsetId] = (int)pair.Key;
        }

        _ = original;
        return map;
    }

    private static List<int> ReadFaceOffsets(byte[] bytes)
    {
        if (BinaryPrimitives.ReadUInt32BigEndian(bytes) != TtcTag)
        {
            return [0];
        }

        var faceCount = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(8));
        if (faceCount <= 0 || faceCount > 128)
        {
            throw new InvalidDataException($"ttcf 报告的 face 数不合理（{faceCount}）");
        }

        var offsets = new List<int>();
        for (var i = 0; i < faceCount; i++)
        {
            var position = 12 + (i * 4);
            if (position + 4 > bytes.Length)
            {
                break;
            }

            offsets.Add((int)BinaryPrimitives.ReadUInt32BigEndian(
                bytes.AsSpan(position)));
        }

        if (offsets.Count == 0)
        {
            throw new InvalidDataException("ttcf 头里没有 face 偏移");
        }

        return offsets;
    }

    private static TrueTypeFont ParseFace(
        string path,
        byte[] bytes,
        int offset,
        int faceIndex)
    {
        if (offset < 0 || offset + 12 > bytes.Length)
        {
            throw new InvalidDataException($"face 偏移越界（{offset}）");
        }

        var version = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset));
        if (version == CffTag)
        {
            throw new NotSupportedException("这是 CFF/OTF 字体（没有 glyf 表）");
        }

        if (version != TrueTypeTag && version != TrueTypeAppleTag)
        {
            throw new NotSupportedException($"未知的 sfnt 版本 0x{version:X8}");
        }

        var tableCount = BinaryPrimitives.ReadUInt16BigEndian(
            bytes.AsSpan(offset + 4));
        var tables = new Dictionary<uint, (int Offset, int Length)>();
        for (var i = 0; i < tableCount; i++)
        {
            var record = offset + 12 + (i * 16);
            if (record + 16 > bytes.Length)
            {
                throw new InvalidDataException("表目录被截断");
            }

            var tag = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(record));
            var tableOffset = (int)BinaryPrimitives.ReadUInt32BigEndian(
                bytes.AsSpan(record + 8));
            var tableLength = (int)BinaryPrimitives.ReadUInt32BigEndian(
                bytes.AsSpan(record + 12));
            if (tableOffset < 0 || tableLength <= 0 ||
                tableOffset + tableLength > bytes.Length)
            {
                continue;
            }

            tables[tag] = (tableOffset, tableLength);
        }

        var head = Slice(bytes, tables, Tag("head"));
        var hhea = Slice(bytes, tables, Tag("hhea"));
        var maxp = Slice(bytes, tables, Tag("maxp"));
        var hmtx = Slice(bytes, tables, Tag("hmtx"));
        var loca = Slice(bytes, tables, Tag("loca"));
        var glyf = Slice(bytes, tables, Tag("glyf"));
        var cmap = Slice(bytes, tables, Tag("cmap"));
        var name = tables.ContainsKey(Tag("name"))
            ? Slice(bytes, tables, Tag("name"))
            : null;

        var unitsPerEm = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(18));
        if (unitsPerEm == 0)
        {
            throw new InvalidDataException("head.unitsPerEm 为 0");
        }

        var glyphCount = BinaryPrimitives.ReadUInt16BigEndian(maxp.AsSpan(4));
        var numberOfHMetrics = BinaryPrimitives.ReadUInt16BigEndian(hhea.AsSpan(34));
        if (glyphCount == 0 || numberOfHMetrics == 0)
        {
            throw new InvalidDataException("maxp 或 hhea 报告 0 个字形");
        }

        var cmapSelector = CmapSubtable.Parse(cmap, glyphCount)
            ?? throw new InvalidDataException("cmap 里没有可用的 Unicode 子表");

        var indexFormat = BinaryPrimitives.ReadInt16BigEndian(head.AsSpan(50));
        var locationOffsets = ReadLoca(loca, indexFormat, glyphCount, glyf.Length);
        var glyphData = new byte[]?[glyphCount];
        for (var i = 0; i < glyphCount; i++)
        {
            var start = locationOffsets[i];
            var end = locationOffsets[i + 1];
            if (end > start && end <= glyf.Length)
            {
                glyphData[i] = glyf[start..end];
            }
        }

        var (advanceWidths, leftSideBearings) = ReadMetrics(
            hmtx,
            glyphCount,
            numberOfHMetrics);
        var (familyName, fullName, bold, italic) = ReadNames(name);
        if (familyName.Length == 0)
        {
            familyName = System.IO.Path.GetFileNameWithoutExtension(path);
        }

        var font = new TrueTypeFont(
            path,
            faceIndex,
            familyName,
            fullName,
            bold,
            italic,
            unitsPerEm,
            BinaryPrimitives.ReadInt16BigEndian(head.AsSpan(36)),
            BinaryPrimitives.ReadInt16BigEndian(head.AsSpan(38)),
            BinaryPrimitives.ReadInt16BigEndian(head.AsSpan(40)),
            BinaryPrimitives.ReadInt16BigEndian(head.AsSpan(42)),
            glyphCount,
            numberOfHMetrics,
            head,
            hhea,
            maxp,
            hmtx,
            name,
            glyphData,
            advanceWidths,
            leftSideBearings,
            cmapSelector,
            [.. tables.Keys.Select(TagName)]);

        if (name is null)
        {
            font._warnings.Add("字体缺少 name 表，字体名用文件名代替。");
        }

        return font;
    }

    private static (ushort[] Advances, short[] Bearings) ReadMetrics(
        byte[] hmtx,
        int glyphCount,
        int numberOfHMetrics)
    {
        var advances = new ushort[glyphCount];
        var bearings = new short[glyphCount];
        var available = hmtx.Length / 4;
        var metrics = Math.Clamp(numberOfHMetrics, 1, Math.Min(glyphCount, Math.Max(1, available)));
        ushort lastAdvance = 0;
        for (var i = 0; i < glyphCount; i++)
        {
            if (i < metrics)
            {
                lastAdvance = BinaryPrimitives.ReadUInt16BigEndian(hmtx.AsSpan(i * 4));
                bearings[i] = BinaryPrimitives.ReadInt16BigEndian(
                    hmtx.AsSpan((i * 4) + 2));
            }

            advances[i] = lastAdvance;
        }

        // numberOfHMetrics 之后的字形只有 leftSideBearing 数组。
        var extraStart = metrics * 4;
        for (var i = metrics; i < glyphCount; i++)
        {
            var position = extraStart + ((i - metrics) * 2);
            if (position + 2 <= hmtx.Length)
            {
                bearings[i] = BinaryPrimitives.ReadInt16BigEndian(
                    hmtx.AsSpan(position));
            }
        }

        return (advances, bearings);
    }

    private static int[] ReadLoca(
        byte[] loca,
        int indexFormat,
        int glyphCount,
        int glyfLength)
    {
        var offsets = new int[glyphCount + 1];
        for (var i = 0; i <= glyphCount; i++)
        {
            var value = indexFormat switch
            {
                0 when (i * 2) + 2 <= loca.Length =>
                    BinaryPrimitives.ReadUInt16BigEndian(loca.AsSpan(i * 2)) * 2,
                1 when (i * 4) + 4 <= loca.Length =>
                    (int)BinaryPrimitives.ReadUInt32BigEndian(loca.AsSpan(i * 4)),
                _ => 0
            };
            offsets[i] = Math.Clamp(value, 0, glyfLength);
        }

        // loca 必须单调不减；坏字体按 0 处理，别把写出器拖崩。
        for (var i = 1; i <= glyphCount; i++)
        {
            if (offsets[i] < offsets[i - 1])
            {
                offsets[i] = offsets[i - 1];
            }
        }

        return offsets;
    }

    private ushort GetAdvanceUnits(ushort glyphId)
    {
        if (glyphId >= _advanceWidths.Length)
        {
            return 0;
        }

        var advance = _advanceWidths[glyphId];
        return advance != 0 ? advance : _advanceWidths[0];
    }

    private IReadOnlyList<ushort> ReadComponents(ushort glyphId)
    {
        var result = new List<ushort>();
        var data = glyphId < _glyphData.Length ? _glyphData[glyphId] : null;
        if (data is null || data.Length < 10)
        {
            return result;
        }

        if (BinaryPrimitives.ReadInt16BigEndian(data) >= 0)
        {
            return result;
        }

        var position = 10;
        while (position + 4 <= data.Length)
        {
            var flags = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position));
            result.Add(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position + 2)));
            position += 4;
            position += ArgumentBytes(flags);
            if ((flags & 0x0008) != 0)
            {
                position += 2;
            }
            else if ((flags & 0x0040) != 0)
            {
                position += 4;
            }
            else if ((flags & 0x0080) != 0)
            {
                position += 8;
            }

            if ((flags & 0x0020) == 0)
            {
                break;
            }
        }

        return result;
    }

    /// <summary>glyf 表 + 每个子集字形的起始偏移（已 4 字节对齐）+ 度量上界。</summary>
    private (byte[] Data, int[] Offsets, GlyphMetrics Metrics) BuildGlyf(
        ushort[] original,
        ushort[] newIds)
    {
        using var writer = new MemoryStream();
        var offsets = new int[original.Length + 1];
        var metrics = new GlyphMetrics();
        for (var i = 0; i < original.Length; i++)
        {
            offsets[i] = (int)writer.Length;
            var data = _glyphData[original[i]];
            if (data is null || data.Length == 0)
            {
                continue;
            }

            writer.Write(RewriteComponents(data, newIds));
            Accumulate(data, 0, ref metrics);
            while (writer.Length % 4 != 0)
            {
                writer.WriteByte(0);
            }
        }

        offsets[original.Length] = (int)writer.Length;
        return (writer.ToArray(), offsets, metrics);
    }

    /// <summary>
    /// 统计 maxp 需要的上界。复合字形递归展开，深度上限 8 层防止坏字体死循环。
    /// </summary>
    private void Accumulate(byte[] data, int depth, ref GlyphMetrics metrics)
    {
        if (data.Length < 10 || depth > 8)
        {
            return;
        }

        var contours = BinaryPrimitives.ReadInt16BigEndian(data);
        if (contours >= 0)
        {
            metrics.MaxPoints = Math.Max(metrics.MaxPoints, CountSimplePoints(data));
            metrics.MaxContours = Math.Max(metrics.MaxContours, contours);
            return;
        }

        var position = 10;
        var components = 0;
        var points = 0;
        var componentContours = 0;
        while (position + 4 <= data.Length)
        {
            var flags = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position));
            var component = BinaryPrimitives.ReadUInt16BigEndian(
                data.AsSpan(position + 2));
            components++;
            if (component < _glyphData.Length && _glyphData[component] is { } child)
            {
                if (BinaryPrimitives.ReadInt16BigEndian(child) >= 0)
                {
                    points += CountSimplePoints(child);
                    componentContours += Math.Max(
                        0,
                        (int)BinaryPrimitives.ReadInt16BigEndian(child));
                }
                else
                {
                    var nested = new GlyphMetrics();
                    Accumulate(child, depth + 1, ref nested);
                    points += nested.MaxPoints;
                    componentContours += nested.MaxContours;
                    metrics.MaxComponentDepth = Math.Max(
                        metrics.MaxComponentDepth,
                        nested.MaxComponentDepth + 1);
                }
            }

            position += 4;
            position += (flags & 0x0001) != 0 ? 4 : 2;
            if ((flags & 0x0008) != 0)
            {
                position += 2;
            }
            else if ((flags & 0x0040) != 0)
            {
                position += 4;
            }
            else if ((flags & 0x0080) != 0)
            {
                position += 8;
            }

            if ((flags & 0x0020) == 0)
            {
                break;
            }
        }

        metrics.MaxComponentElements = Math.Max(metrics.MaxComponentElements, components);
        metrics.MaxComponentDepth = Math.Max(metrics.MaxComponentDepth, 1);
        metrics.MaxCompositePoints = Math.Max(metrics.MaxCompositePoints, points);
        metrics.MaxCompositeContours = Math.Max(
            metrics.MaxCompositeContours,
            componentContours);
        metrics.MaxPoints = Math.Max(metrics.MaxPoints, points);
        metrics.MaxContours = Math.Max(metrics.MaxContours, componentContours);
    }

    private static int CountSimplePoints(byte[] data)
    {
        var contours = BinaryPrimitives.ReadInt16BigEndian(data);
        if (contours <= 0)
        {
            return 0;
        }

        var endPoints = 10 + ((contours - 1) * 2);
        return endPoints + 2 <= data.Length
            ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(endPoints)) + 1
            : 0;
    }

    /// <summary>
    /// 子集 maxp。只写 1.0 版本要求的字段；<c>numGlyphs</c> 改成子集大小是关键，
    /// 其余用真实统计值（不沿用源字体的巨大上界，避免消费端按它分配内存）。
    /// </summary>
    private static byte[] BuildMaxp(int glyphCount, GlyphMetrics metrics)
    {
        var maxp = new byte[32];
        BinaryPrimitives.WriteUInt32BigEndian(maxp, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(4), (ushort)glyphCount);
        BinaryPrimitives.WriteUInt16BigEndian(
            maxp.AsSpan(6),
            (ushort)Math.Min(ushort.MaxValue, metrics.MaxPoints));
        BinaryPrimitives.WriteUInt16BigEndian(
            maxp.AsSpan(8),
            (ushort)Math.Min(ushort.MaxValue, metrics.MaxContours));
        BinaryPrimitives.WriteUInt16BigEndian(
            maxp.AsSpan(10),
            (ushort)Math.Min(ushort.MaxValue, metrics.MaxCompositePoints));
        BinaryPrimitives.WriteUInt16BigEndian(
            maxp.AsSpan(12),
            (ushort)Math.Min(ushort.MaxValue, metrics.MaxCompositeContours));
        // maxZones 固定 2（标准值），maxTwilightPoints 沿用 0：子集不做 hinting。
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(14), 2);
        BinaryPrimitives.WriteUInt16BigEndian(
            maxp.AsSpan(26),
            (ushort)Math.Min(ushort.MaxValue, metrics.MaxComponentElements));
        BinaryPrimitives.WriteUInt16BigEndian(
            maxp.AsSpan(28),
            (ushort)Math.Min(ushort.MaxValue, metrics.MaxComponentDepth));
        return maxp;
    }

    private struct GlyphMetrics
    {
        public int MaxPoints;

        public int MaxContours;

        public int MaxCompositePoints;

        public int MaxCompositeContours;

        public int MaxComponentElements;

        public int MaxComponentDepth;
    }

    /// <summary>
    /// 复合字形的部件编号换成子集内的新编号，flags 归一化为"参数一律 16 位"，
    /// 只保留 ARG_1_AND_2_ARE_WORDS / WE_HAVE_A_SCALE / X_AND_Y_SCALE /
    /// TWO_BY_TWO / MORE_COMPONENTS。
    /// </summary>
    private static byte[] RewriteComponents(byte[] data, ushort[] newIds)
    {
        if (data.Length < 10 || BinaryPrimitives.ReadInt16BigEndian(data) >= 0)
        {
            return data;
        }

        var output = new List<byte>(data.Length + 8);
        output.AddRange(data.AsSpan(0, 10));
        var position = 10;
        while (position + 4 <= data.Length)
        {
            var flags = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position));
            var component = BinaryPrimitives.ReadUInt16BigEndian(
                data.AsSpan(position + 2));
            position += 4;
            if (!TryReadArguments(data, position, flags, out var arg1, out var arg2))
            {
                // 解析不了就整段原样返回：宁可多留几个原始字形，也不能产出错轮廓。
                return data;
            }

            position += ArgumentBytes(flags);
            var newFlags = (ushort)(flags & 0x0001);
            var scale = new List<byte>(8);
            if ((flags & 0x0008) != 0)
            {
                newFlags |= 0x0008;
                scale.AddRange(SliceAt(data, position, 2));
                position += 2;
            }
            else if ((flags & 0x0040) != 0)
            {
                newFlags |= 0x0040;
                scale.AddRange(SliceAt(data, position, 4));
                position += 4;
            }
            else if ((flags & 0x0080) != 0)
            {
                newFlags |= 0x0080;
                scale.AddRange(SliceAt(data, position, 8));
                position += 8;
            }

            if ((flags & 0x0020) != 0)
            {
                newFlags |= 0x0020;
            }

            var mapped = component < newIds.Length ? newIds[component] : (ushort)0;
            var record = new byte[8];
            BinaryPrimitives.WriteUInt16BigEndian(record, newFlags);
            BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(2), mapped);
            BinaryPrimitives.WriteInt16BigEndian(record.AsSpan(4), arg1);
            BinaryPrimitives.WriteInt16BigEndian(record.AsSpan(6), arg2);
            output.AddRange(record);
            output.AddRange(scale);

            if ((flags & 0x0020) == 0)
            {
                break;
            }
        }

        return [.. output];
    }

    private static int ArgumentBytes(ushort flags) =>
        (flags & 0x0001) != 0 ? 4 : 2;

    private static bool TryReadArguments(
        byte[] data,
        int position,
        ushort flags,
        out short arg1,
        out short arg2)
    {
        arg1 = 0;
        arg2 = 0;
        if (position + ArgumentBytes(flags) > data.Length)
        {
            return false;
        }

        if ((flags & 0x0001) != 0)
        {
            arg1 = BinaryPrimitives.ReadInt16BigEndian(data.AsSpan(position));
            arg2 = BinaryPrimitives.ReadInt16BigEndian(data.AsSpan(position + 2));
            return true;
        }

        arg1 = (sbyte)data[position];
        arg2 = (sbyte)data[position + 1];
        return true;
    }

    private static byte[] SliceAt(byte[] data, int offset, int length) =>
        offset + length <= data.Length
            ? data[offset..(offset + length)]
            : new byte[length];

    /// <summary>
    /// 建 loca 表。偏移都按 4 字节对齐，所以短格式（÷2）总是够用；
    /// 关键是必须把 head.indexToLocFormat 一起改成实际格式——消费端（含 PdfPig）
    /// 只用这个字段决定按 2 字节还是 4 字节读 loca，不一致就会把字形数据读错位。
    /// </summary>
    private byte[] BuildLoca(int[] offsets, byte[] head)
    {
        var useShort = offsets[^1] / 2 <= ushort.MaxValue;
        BinaryPrimitives.WriteInt16BigEndian(
            head.AsSpan(50),
            useShort ? (short)0 : (short)1);
        var loca = new byte[offsets.Length * (useShort ? 2 : 4)];
        for (var i = 0; i < offsets.Length; i++)
        {
            if (useShort)
            {
                BinaryPrimitives.WriteUInt16BigEndian(
                    loca.AsSpan(i * 2),
                    (ushort)(offsets[i] / 2));
            }
            else
            {
                BinaryPrimitives.WriteUInt32BigEndian(
                    loca.AsSpan(i * 4),
                    (uint)offsets[i]);
            }
        }

        return loca;
    }

    private byte[] BuildHmtx(ushort[] original)
    {
        var hmtx = new byte[original.Length * 4];
        for (var i = 0; i < original.Length; i++)
        {
            var glyph = original[i];
            var advance = glyph < _advanceWidths.Length
                ? _advanceWidths[glyph]
                : (ushort)0;
            var bearing = glyph < _leftSideBearings.Length
                ? _leftSideBearings[glyph]
                : (short)0;
            BinaryPrimitives.WriteUInt16BigEndian(hmtx.AsSpan(i * 4), advance);
            BinaryPrimitives.WriteInt16BigEndian(hmtx.AsSpan((i * 4) + 2), bearing);
        }

        return hmtx;
    }

    /// <summary>
    /// 拼出子集字体：目录按 tag 排序、表体 4 字节对齐、glyf 放最后，
    /// head.checkSumAdjustment 最后回填。
    /// </summary>
    private byte[] Assemble(
        byte[] glyf,
        byte[] loca,
        byte[] hmtx,
        byte[] head,
        byte[] maxp)
    {
        var entries = new List<(string Tag, byte[] Data)>
        {
            ("cmap", SubsetCmap()),
            ("head", head),
            ("hhea", [.. _hhea]),
            ("hmtx", hmtx),
            ("loca", loca),
            ("maxp", maxp),
            ("glyf", glyf)
        };
        if (_name is not null && _name.Length > 0)
        {
            entries.Add(("name", _name));
        }

        entries.Sort((left, right) => string.CompareOrdinal(left.Tag, right.Tag));

        var tableCount = entries.Count;
        var tableDirectoryLength = 12 + (tableCount * 16);
        var position = tableDirectoryLength;
        var layout = new List<(string Tag, byte[] Data, int Offset)>();
        foreach (var entry in entries)
        {
            layout.Add((entry.Tag, entry.Data, position));
            position += Pad(entry.Data.Length);
        }

        var font = new byte[position];
        BinaryPrimitives.WriteUInt32BigEndian(font, TrueTypeTag);
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(4), (ushort)tableCount);

        var searchRange = 1;
        var entrySelector = 0;
        while (searchRange * 2 <= tableCount)
        {
            searchRange *= 2;
            entrySelector++;
        }

        searchRange *= 16;
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(6), (ushort)searchRange);
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(8), (ushort)entrySelector);
        BinaryPrimitives.WriteUInt16BigEndian(
            font.AsSpan(10),
            (ushort)((tableCount * 16) - searchRange));

        var record = 12;
        foreach (var (tag, data, tableOffset) in layout)
        {
            Encoding.ASCII.GetBytes(tag).CopyTo(font, record);
            BinaryPrimitives.WriteUInt32BigEndian(
                font.AsSpan(record + 4),
                Checksum(data));
            BinaryPrimitives.WriteUInt32BigEndian(
                font.AsSpan(record + 8),
                (uint)tableOffset);
            BinaryPrimitives.WriteUInt32BigEndian(
                font.AsSpan(record + 12),
                (uint)data.Length);
            data.CopyTo(font, tableOffset);
            record += 16;
        }

        var headOffset = layout.First(entry => entry.Tag == "head").Offset;
        BinaryPrimitives.WriteUInt32BigEndian(font.AsSpan(headOffset + 8), 0);
        var adjustment = 0xB1B0AFBA - Checksum(font);
        BinaryPrimitives.WriteUInt32BigEndian(
            font.AsSpan(headOffset + 8),
            adjustment);
        return font;
    }

    /// <summary>
    /// 一个空的 format 4 cmap：Identity-H 编码下消费端只用 CIDToGIDMap，
    /// 保留合法的 cmap 只是为了让挑剔的校验器闭嘴。
    /// </summary>
    private static byte[] SubsetCmap() =>
    [
        0x00, 0x00, 0x00, 0x01,
        0x00, 0x03, 0x00, 0x01, 0x00, 0x00, 0x00, 0x0C,
        0x00, 0x04, 0x00, 0x18,
        0x00, 0x00, 0x00, 0x00,
        0x00, 0x01, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00,
        0x00, 0x01, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00
    ];

    private static int Pad(int length) => (length + 3) & ~3;

    private static uint Checksum(byte[] data)
    {
        uint sum = 0;
        for (var i = 0; i < data.Length; i += 4)
        {
            uint value = 0;
            for (var b = 0; b < 4; b++)
            {
                value <<= 8;
                var index = i + b;
                if (index < data.Length)
                {
                    value |= data[index];
                }
            }

            sum += value;
        }

        return sum;
    }

    private static (string Family, string Full, bool Bold, bool Italic) ReadNames(
        byte[]? name)
    {
        if (name is null || name.Length < 6)
        {
            return (string.Empty, string.Empty, false, false);
        }

        var count = BinaryPrimitives.ReadUInt16BigEndian(name.AsSpan(2));
        var stringOffset = BinaryPrimitives.ReadUInt16BigEndian(name.AsSpan(4));
        var family = string.Empty;
        var full = string.Empty;
        var subfamily = string.Empty;
        var bestScore = -1;
        for (var i = 0; i < count; i++)
        {
            var record = 6 + (i * 12);
            if (record + 12 > name.Length)
            {
                break;
            }

            var platform = BinaryPrimitives.ReadUInt16BigEndian(name.AsSpan(record));
            var nameId = BinaryPrimitives.ReadUInt16BigEndian(name.AsSpan(record + 6));
            var length = BinaryPrimitives.ReadUInt16BigEndian(name.AsSpan(record + 8));
            var offset = BinaryPrimitives.ReadUInt16BigEndian(name.AsSpan(record + 10));
            var position = stringOffset + offset;
            if (position < 0 || position + length > name.Length ||
                nameId is not (1 or 2 or 4))
            {
                continue;
            }

            var value = DecodeName(name, position, length, platform);
            if (value.Length == 0)
            {
                continue;
            }

            var score = platform switch
            {
                3 => 3,
                0 => 2,
                1 => 1,
                _ => 0
            };
            switch (nameId)
            {
                case 1:
                    if (score > bestScore || family.Length == 0)
                    {
                        family = value;
                        bestScore = Math.Max(bestScore, score);
                    }

                    break;
                case 4:
                    full = value;
                    break;
                case 2:
                    subfamily = value;
                    break;
                default:
                    break;
            }
        }

        return (
            family,
            full,
            subfamily.Contains("Bold", StringComparison.OrdinalIgnoreCase),
            subfamily.Contains("Italic", StringComparison.OrdinalIgnoreCase) ||
                subfamily.Contains("Oblique", StringComparison.OrdinalIgnoreCase));
    }

    private static string DecodeName(
        byte[] name,
        int position,
        int length,
        ushort platform)
    {
        if (platform is not (0 or 3))
        {
            return Encoding.ASCII.GetString(name, position, length).Trim();
        }

        return Encoding.BigEndianUnicode.GetString(name, position, length).Trim();
    }

    private static byte[] Slice(
        byte[] bytes,
        Dictionary<uint, (int Offset, int Length)> tables,
        uint tag)
    {
        if (!tables.TryGetValue(tag, out var table))
        {
            throw new InvalidDataException($"缺少 {TagName(tag)} 表");
        }

        return bytes[table.Offset..(table.Offset + table.Length)];
    }

    private static uint Tag(string value) =>
        ((uint)value[0] << 24) | ((uint)value[1] << 16) |
        ((uint)value[2] << 8) | value[3];

    private static string TagName(uint tag) =>
        string.Create(
            4,
            tag,
            static (span, value) =>
            {
                span[0] = (char)((value >> 24) & 0xFF);
                span[1] = (char)((value >> 16) & 0xFF);
                span[2] = (char)((value >> 8) & 0xFF);
                span[3] = (char)(value & 0xFF);
            });

    /// <summary>
    /// 一个 cmap 子表。cmap 只被解析成"字符 → 字形"的查询，不做全量展开：
    /// simsun 有三万多字形，全量建表纯粹浪费内存。
    /// </summary>
    private abstract class CmapSubtable
    {
        public static CmapSubtable? Parse(byte[] cmap, int glyphCount)
        {
            if (cmap.Length < 4)
            {
                return null;
            }

            var tableCount = BinaryPrimitives.ReadUInt16BigEndian(cmap.AsSpan(2));
            CmapSubtable? best = null;
            var bestScore = -1;
            for (var i = 0; i < tableCount; i++)
            {
                var record = 4 + (i * 8);
                if (record + 8 > cmap.Length)
                {
                    break;
                }

                var platform = BinaryPrimitives.ReadUInt16BigEndian(cmap.AsSpan(record));
                var encoding = BinaryPrimitives.ReadUInt16BigEndian(
                    cmap.AsSpan(record + 2));
                var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(
                    cmap.AsSpan(record + 4));
                if (offset < 0 || offset + 4 > cmap.Length)
                {
                    continue;
                }

                // 打分：Windows/Unicode 全量 > BMP，高于 Mac 与符号表。
                var score = (platform, encoding) switch
                {
                    (3, 10) => 5,
                    (0, 4) => 5,
                    (3, 1) => 4,
                    (0, 3) => 4,
                    (0, 0) => 3,
                    (0, 1) => 2,
                    (0, 2) => 2,
                    (0, 6) => 2,
                    (3, 0) => 1,
                    _ => 0
                };
                if (score == 0 || score <= bestScore)
                {
                    continue;
                }

                var parsed = Create(cmap, offset);
                if (parsed is null)
                {
                    continue;
                }

                best = parsed;
                bestScore = score;
            }

            return best;
        }

        public abstract ushort Map(uint codePoint, int glyphCount);

        private static CmapSubtable? Create(byte[] cmap, int offset)
        {
            var format = BinaryPrimitives.ReadUInt16BigEndian(cmap.AsSpan(offset));
            return format switch
            {
                0 when offset + 262 <= cmap.Length => new Format0(cmap, offset),
                4 when offset + 16 <= cmap.Length => new Format4(cmap, offset),
                6 when offset + 10 <= cmap.Length => new Format6(cmap, offset),
                12 when offset + 16 <= cmap.Length => new Format12(cmap, offset),
                _ => null
            };
        }

        private sealed class Format0(byte[] cmap, int offset) : CmapSubtable
        {
            public override ushort Map(uint codePoint, int glyphCount) =>
                codePoint > 0xFF ? (ushort)0 : cmap[offset + 6 + (int)codePoint];
        }

        private sealed class Format6(byte[] cmap, int offset) : CmapSubtable
        {
            public override ushort Map(uint codePoint, int glyphCount)
            {
                var first = BinaryPrimitives.ReadUInt16BigEndian(cmap.AsSpan(offset + 6));
                var count = BinaryPrimitives.ReadUInt16BigEndian(cmap.AsSpan(offset + 8));
                if (codePoint < first || codePoint >= first + count)
                {
                    return 0;
                }

                var position = offset + 10 + (((int)codePoint - first) * 2);
                return position + 2 <= cmap.Length
                    ? BinaryPrimitives.ReadUInt16BigEndian(cmap.AsSpan(position))
                    : (ushort)0;
            }
        }

        private sealed class Format4(byte[] cmap, int offset) : CmapSubtable
        {
            public override ushort Map(uint codePoint, int glyphCount)
            {
                if (codePoint > 0xFFFF)
                {
                    return 0;
                }

                var segmentCount = BinaryPrimitives.ReadUInt16BigEndian(
                    cmap.AsSpan(offset + 6));
                var endCodes = offset + 14;
                var startCodes = endCodes + (segmentCount * 2) + 2;
                var deltas = startCodes + (segmentCount * 2);
                var rangeOffsets = deltas + (segmentCount * 2);
                if (segmentCount == 0 || rangeOffsets + (segmentCount * 2) > cmap.Length)
                {
                    return 0;
                }

                var code = (int)codePoint;
                for (var i = 0; i < segmentCount; i++)
                {
                    var end = BinaryPrimitives.ReadUInt16BigEndian(
                        cmap.AsSpan(endCodes + (i * 2)));
                    if (end < code)
                    {
                        continue;
                    }

                    var start = BinaryPrimitives.ReadUInt16BigEndian(
                        cmap.AsSpan(startCodes + (i * 2)));
                    if (start > code)
                    {
                        return 0;
                    }

                    var delta = BinaryPrimitives.ReadInt16BigEndian(
                        cmap.AsSpan(deltas + (i * 2)));
                    var rangeOffset = BinaryPrimitives.ReadUInt16BigEndian(
                        cmap.AsSpan(rangeOffsets + (i * 2)));
                    if (rangeOffset == 0)
                    {
                        return (ushort)((code + delta) & 0xFFFF);
                    }

                    var glyphPosition = rangeOffsets + (i * 2) + rangeOffset +
                        ((code - start) * 2);
                    if (glyphPosition + 2 > cmap.Length)
                    {
                        return 0;
                    }

                    var glyph = BinaryPrimitives.ReadUInt16BigEndian(
                        cmap.AsSpan(glyphPosition));
                    return glyph == 0
                        ? (ushort)0
                        : (ushort)((glyph + delta) & 0xFFFF);
                }

                return 0;
            }
        }

        private sealed class Format12(byte[] cmap, int offset) : CmapSubtable
        {
            public override ushort Map(uint codePoint, int glyphCount)
            {
                var groupCount = (int)BinaryPrimitives.ReadUInt32BigEndian(
                    cmap.AsSpan(offset + 12));
                var position = offset + 16;
                for (var i = 0; i < groupCount; i++)
                {
                    if (position + 12 > cmap.Length)
                    {
                        return 0;
                    }

                    var start = BinaryPrimitives.ReadUInt32BigEndian(
                        cmap.AsSpan(position));
                    var end = BinaryPrimitives.ReadUInt32BigEndian(
                        cmap.AsSpan(position + 4));
                    var startGlyph = BinaryPrimitives.ReadUInt32BigEndian(
                        cmap.AsSpan(position + 8));
                    if (codePoint >= start && codePoint <= end)
                    {
                        var glyph = startGlyph + (codePoint - start);
                        return glyph > ushort.MaxValue || glyph >= glyphCount
                            ? (ushort)0
                            : (ushort)glyph;
                    }

                    if (start > codePoint)
                    {
                        return 0;
                    }

                    position += 12;
                }

                return 0;
            }
        }
    }

    /// <summary>子集化结果：字形映射 + 字体文件字节 + ToUnicode 映射。</summary>
    public sealed record TrueTypeSubset(
        IReadOnlyList<ushort> OriginalGlyphIds,
        ushort[] GlyphIdMap,
        byte[] FontFile,
        IReadOnlyDictionary<ushort, int> ToUnicode)
    {
        /// <summary>子集字形号 → 宽度（1/1000 em），PDF 的 /W 数组用。</summary>
        public IReadOnlyDictionary<int, int> AdvanceWidths { get; init; } =
            new Dictionary<int, int>();
    }

    public override string ToString() =>
        $"{FamilyName} (face {FaceIndex}, {GlyphCount} glyphs, upem {UnitsPerEm})";
}
