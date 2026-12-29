using System.Text;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Text;
using SkiaSharp;

namespace LightTranslate.Infrastructure.Reading;

public static partial class NotebookExport
{
    public static string[][] TableCells(string source)
    {
        var rows = source.TrimEnd('\r', '\n').ReplaceLineEndings("\n").Split('\n')
            .Select(s => s.Split('\t')).ToArray();
        var columns = rows.Max(r => r.Length);
        if (columns > 16 || rows.Length > 2000)
            throw new InvalidDataException("单张数据表最多 16 列、2,000 行，请拆分为多张表。");
        return rows.Select(r => r.Concat(Enumerable.Repeat("", columns - r.Length)).ToArray()).ToArray();
    }

    public static IEnumerable<Part> ResearchContents(ResearchNotebook book)
    {
        yield return new(Format.Title, string.IsNullOrWhiteSpace(book.Title) ? "研究笔记" : book.Title);
        foreach (var item in book.Items.Where(i => i.HasContent))
        {
            var lecture = item.MethodSlot?.Contains("/guide/", StringComparison.Ordinal) == true;
            var chapter = item.MethodSlot?.StartsWith("method/", StringComparison.Ordinal) == true &&
                item.MethodSlot.Count(c => c == '/') == 1;
            if (!string.IsNullOrWhiteSpace(item.Title))
                yield return new(item.Kind == NoteElement.Section || chapter || lecture ? Format.Section : Format.Heading, item.Title);
            if (item.Panels.Count > 0)
            {
                for (var i = 0; i < item.Panels.Count; i++)
                {
                    var panel = item.Panels[i];
                    yield return new(Format.Detail, $"图组 {i + 1}　{panel.Summary}");
                    var subset = new ResearchNotebook("", [panel with { Title = "" }]);
                    foreach (var child in ResearchContents(subset).Skip(1)) yield return child;
                }
            }
            if (item.Image is { Length: > 0 } bytes)
            {
                using var codec = SKCodec.Create(new MemoryStream(bytes, false));
                if (codec is null || (long)codec.Info.Width * codec.Info.Height > 20_000_000)
                    throw new InvalidDataException("一幅原图不可读或过大，导出已中止。");
                yield return new(Format.Image, item.Summary, bytes, codec.Info.Width, codec.Info.Height);
            }
            if (item.Citation.Length > 0) yield return new(Format.Detail, "出处　" + item.Citation);
            if (item.Quote.Length > 0) yield return new(Format.Quote, "原文　" + item.Quote);
            if (item.Translation.Length > 0) yield return new(Format.Text, "译文　" + item.Translation);
            if (item.Context.Length > 0) yield return new(Format.Quote, "正文依据　" + item.Context);
            if (!string.IsNullOrWhiteSpace(item.Table)) yield return new(Format.Grid, PaperRecord.WithCitations(item));
            if (!string.IsNullOrWhiteSpace(item.Body))
            {
                var body = item.Kind == NoteElement.Formula && !item.Body.TrimStart().StartsWith('$')
                    && !item.Body.TrimStart().StartsWith(@"\[", StringComparison.Ordinal)
                    ? "$$" + item.Body + "$$" : item.Body;
                if (lecture)
                {
                    // 把串讲各步转成原生大纲项，个人笔记、引句和出处仍是可编辑段落。
                    foreach (var line in body.ReplaceLineEndings("\n").Split('\n'))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var heading = line is "对图复述" or "需要核对" or "完整复述" ||
                            (line.Length is > 3 and < 75 && char.IsAsciiDigit(line[0]) && line[1] == '.' && line[2] == ' ');
                        var style = heading ? Format.Heading :
                            line.StartsWith("图中位置　", StringComparison.Ordinal) ? Format.Detail :
                            line.StartsWith("第 ", StringComparison.Ordinal) && line.Contains('“') ? Format.Quote : Format.Text;
                        yield return new(style, line);
                    }
                }
                else yield return new(Format.Text, (item.Source.Length > 0 ? "我的笔记　" : "") + body);
            }
            if (item.Ink is { Preview.Length: > 0 } ink)
            {
                using var codec = SKCodec.Create(new MemoryStream(ink.Preview, false));
                if (codec == null || (long)codec.Info.Width * codec.Info.Height > 20_000_000)
                    throw new InvalidDataException("手写笔记预览无法读取，已停止导出。");
                yield return new(Format.Image, "手写笔记", ink.Preview, codec.Info.Width, codec.Info.Height);
            }
        }
        // Word、飞书兼容稿、PDF 和 Markdown 共用文末证据页，不依赖私有协议或脚注域。
        var tables = book.Items.Where(x => x.Citations.Count > 0 && x.Table.Length > 0).ToArray();
        for (var t = 0; t < tables.Length; t++)
        {
            var item = tables[t];
            yield return new(Format.Section, tables.Length == 1 ? "对比证据与出处" : $"对比证据与出处　{t+1}　{item.Title}");
            foreach (var source in item.Citations.OrderBy(c => c.Column))
            {
                yield return new(Format.Heading, source.Heading);
                var entry = source.Material with { Title = "", Citations = [] };
                foreach (var part in ResearchContents(new("", [entry])).Skip(1)) yield return part;
            }
        }
    }

    public static async Task<string> WriteResearchAsync(string target, ResearchNotebook book,
        bool feishu, CancellationToken token, Func<MathTextPart, byte[]?>? typeset = null)
    {
        var path = Path.GetFullPath(target);
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if ((feishu && extension != ".docx") || extension is not (".docx" or ".pdf" or ".md"))
            throw new InvalidDataException("请为研究笔记选择正确的导出格式。");
        if (!book.Items.Any(i => i.HasContent)) throw new InvalidDataException("请先加入图片、摘录或正文。");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var created = new List<string>();
        try
        {
            var hint = await Task.Run(() =>
            {
                var parts = ResearchContents(book).ToArray();
                if (feishu) return NotebookWordWriter.WriteFeishu(temp, parts, token, typeset);
                if (extension == ".md")
                {
                    var assets = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".assets");
                    if (Directory.Exists(assets) || File.Exists(assets)) assets += "-" + Guid.NewGuid().ToString("N")[..8];
                    var result = new StringBuilder();
                    foreach (var part in parts)
                    {
                        token.ThrowIfCancellationRequested();
                        if (part.Png is not null)
                        {
                            Directory.CreateDirectory(assets);
                            var name = $"figure-{created.Count + 1:000}.png";
                            var output = Path.Combine(assets, name);
                            using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
                            created.Add(output);
                            stream.Write(part.Png);
                            result.Append("![原图](").Append(Uri.EscapeDataString(Path.GetFileName(assets))).Append('/').Append(name).AppendLine(")");
                        }
                        else if (part.Style == Format.Grid)
                        {
                            var rows = TableCells(part.Text);
                            for (var i = 0; i < rows.Length; i++)
                            {
                                result.Append("| ").Append(string.Join(" | ", rows[i].Select(c => c.Replace("|", @"\|")))).AppendLine(" |");
                                if (i == 0) result.Append('|').AppendLine(string.Concat(Enumerable.Repeat(" --- |", rows[0].Length)));
                            }
                        }
                        else
                        {
                            var prefix = part.Style switch
                            {
                                Format.Title => "# ", Format.Section => "## ", Format.Heading => "### ",
                                Format.Quote => "> ", _ => ""
                            };
                            result.Append(prefix).AppendLine(part.Style == Format.Quote
                                ? part.Text.ReplaceLineEndings("\n> ") : part.Text);
                        }
                        result.AppendLine();
                    }
                    File.WriteAllText(temp, result.ToString());
                    return created.Count > 0 ? "请一起保留图片目录 " + Path.GetFileName(assets) : "";
                }
                var unsupported = 0;
                if (typeset is not null)
                {
                    var expanded = new List<Part>();
                    foreach (var part in parts)
                    {
                        token.ThrowIfCancellationRequested();
                        if (part.Style is not (Format.Text or Format.Quote) ||
                            (!part.Text.Contains("$$") && !part.Text.Contains(@"\[")))
                        { expanded.Add(part); continue; }
                        var buffer = new StringBuilder();
                        void Flush()
                        {
                            if (buffer.ToString().Trim() is { Length: > 0 } s) expanded.Add(part with { Text = s });
                            buffer.Clear();
                        }
                        foreach (var piece in MathTextParser.Parse(part.Text))
                        {
                            if (piece.Kind != MathTextKind.DisplayMath) { buffer.Append(piece.Source); continue; }
                            if (typeset(piece) is not { Length: > 0 } png) { buffer.Append(piece.Source); unsupported++; continue; }
                            using var codec = SKCodec.Create(new MemoryStream(png, false));
                            if (codec is null) { buffer.Append(piece.Source); unsupported++; continue; }
                            Flush();
                            expanded.Add(new(Format.Image, piece.Source, png, codec.Info.Width, codec.Info.Height) { Typeset = true });
                        }
                        Flush();
                    }
                    parts = expanded.ToArray();
                }
                using var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
                var resultHint = unsupported == 0 ? "" : $"有 {unsupported} 条公式保留 LaTeX 源码。";
                if (extension == ".pdf") return resultHint + WritePdf(file, parts, token);
                NotebookWordWriter.Write(file, parts, token);
                return resultHint;
            }, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, true);
            created.Clear();
            return hint;
        }
        finally
        {
            foreach (var item in created.Append(temp))
                try { File.Delete(item); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
