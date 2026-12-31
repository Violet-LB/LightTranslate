using System.Text;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Text;

namespace LightTranslate.Core.Reading;

public static class ReadingNoteWriter
{
    public static string Write(ReadingSnapshot snapshot, string? imageDirectory = null)
    {
        var layout = snapshot.Layout;
        var blocks = ReadingGuide.VisibleBlocks(layout);
        var index = ReadingGuide.Index(blocks);
        var anchors = index.ToDictionary(anchor => anchor.Id, StringComparer.Ordinal);
        var notes = snapshot.Notes.ToDictionary(n => n.BlockId, StringComparer.Ordinal);
        var result = new StringBuilder().Append("# ").AppendLine(Plain(layout.Title)).AppendLine();
        void Attach(MarginMarkup? markup)
        {
            if (markup == null) return;
            if (markup.Description.Length > 0) result.Append("**标记**　").AppendLine(markup.Description).AppendLine();
            foreach (var picture in markup.Pictures)
            {
                if (imageDirectory != null)
                    result.Append("![笔记配图](").Append(Uri.EscapeDataString(imageDirectory))
                        .Append("/note-").Append(picture.Id.ToString("N")).AppendLine(".png)").AppendLine();
                if (picture.Caption.Length > 0) result.Append("图注　").AppendLine(Plain(picture.Caption)).AppendLine();
            }
        }
        if (snapshot.IsExample) result.AppendLine("轻译本地教学示例，数据为演算用的假设值。").AppendLine();
        var source = Path.GetFileName(layout.SourcePath);
        if (source.Length > 0)
            result.Append("来源文件　").AppendLine(Plain(source)).AppendLine();
        if (snapshot.Annotations.Count > 0)
        {
            result.AppendLine("## 原页笔记").AppendLine();
            foreach (var note in snapshot.Annotations.OrderBy(n => n.Page).ThenBy(n => n.Bounds.Top))
            {
                result.Append("### ").Append(Plain(note.DisplayLabel)).Append("　");
                if (source.Length > 0)
                    result.Append('[').Append(note.Locator).Append("](./").Append(Uri.EscapeDataString(source))
                        .Append("#page=").Append(note.Page).Append(')');
                else result.Append(note.Locator);
                result.AppendLine().AppendLine();
                if (imageDirectory is not null)
                    result.Append("![").Append(note.KindName).Append("](")
                        .Append(Uri.EscapeDataString(imageDirectory)).Append('/').Append(note.Id.ToString("N"))
                        .AppendLine(".png)").AppendLine();
                if (note.Quote.Length > 0)
                    result.Append("> ").AppendLine(Quote(note.Quote)).AppendLine();
                if (note.MarginTranslation.Length > 0)
                    result.Append("**译文**　").AppendLine(Plain(note.MarginTranslation)).AppendLine();
                if (note.Comment.Length > 0)
                    result.Append("**我的笔记**　").AppendLine(Plain(note.Comment)).AppendLine();
                Attach(note.Markup);
            }
        }
        foreach (var anchor in index)
        {
            if (!notes.TryGetValue(anchor.Id, out var note)) continue;
            var block = blocks[anchor.Index];
            result.Append("## ").Append(Plain(note.Category)).Append(" · ");
            if (layout.Kind == DocumentKind.Pdf && source.Length > 0)
            {
                // 只写相对路径，绝不把私人目录、盘符或 Windows 用户名带入笔记。
                result.Append('[').Append(anchor.Reference(layout.Kind)).Append("](./")
                    .Append(Uri.EscapeDataString(source)).Append("#page=").Append(anchor.Page).Append(')');
            }
            else result.Append(anchor.Reference(layout.Kind));
            result.AppendLine().AppendLine();
            if (!string.IsNullOrWhiteSpace(note.Origin)) result.Append("来源　").AppendLine(Plain(note.Origin)).AppendLine();
            if (anchor.Section.Length > 0 && anchor.Section != block.Text)
                result.Append("**章节**　").AppendLine(Plain(anchor.Section)).AppendLine();
            if (!string.IsNullOrWhiteSpace(note.Excerpt) &&
                block.Text.Contains(note.Excerpt, StringComparison.Ordinal))
                result.Append("**划选原句**\n\n> ").AppendLine(Quote(note.Excerpt)).AppendLine();
            else if (string.IsNullOrWhiteSpace(block.Text))
                result.Append("> ").Append(ReadingGuide.Describe(block.Kind)).AppendLine("，请查看原页。").AppendLine();
            else
                result.Append("> ").AppendLine(Quote(block.Text)).AppendLine();
            if (!string.IsNullOrWhiteSpace(block.Translation))
            {
                result.Append(note.Excerpt.Length > 0 ? "**所在段落译文**　" :
                    snapshot.Revised.Contains(block.Id) ? "**修订译文**　" : "**译文**　")
                    .AppendLine(Plain(block.Translation)).AppendLine();
                if (TranslationReview.Compare(block.Text, block.Translation, snapshot.Glossary).HasDifferences)
                    result.AppendLine("*原译文的数字、引文或术语存在差异，请核对。*").AppendLine();
                foreach (var cue in Translation.FidelityCheck.Inspect(block.Text, block.Translation, block.Direction))
                    result.Append("*待核对　").Append(cue).AppendLine("*").AppendLine();
            }
            if (anchors.TryGetValue(note.RelatedBlockId, out var related) && related.Id != block.Id)
            {
                var peer = blocks[related.Index];
                result.Append("**对照证据**　");
                if (layout.Kind == DocumentKind.Pdf && source.Length > 0)
                    result.Append('[').Append(related.Reference(layout.Kind)).Append("](./")
                        .Append(Uri.EscapeDataString(source)).Append("#page=").Append(related.Page).Append(')');
                else result.Append(related.Reference(layout.Kind));
                result.Append("\n\n> ").AppendLine(Quote(string.IsNullOrWhiteSpace(peer.Text)
                    ? ReadingGuide.Describe(peer.Kind) + "，请查看原页。" : peer.Text)).AppendLine();
                if (!string.IsNullOrWhiteSpace(peer.Translation))
                    result.Append("**对照段译文**　").AppendLine(Plain(peer.Translation)).AppendLine();
            }
            if (note.OtherPaper is { } other)
            {
                result.Append("**跨文对读**　").Append(Plain(other.Title)).Append(" · ");
                var name = Path.GetFileName(other.FileName);
                if (other.PdfPage > 0 && name.Length > 0)
                    result.Append('[').Append(other.Location).Append("](./")
                        .Append(Uri.EscapeDataString(name)).Append("#page=").Append(other.PdfPage).Append(')');
                else result.Append(other.Location);
                if (name.Length > 0) result.Append(" · ").Append(Plain(name));
                result.Append("\n\n> ").AppendLine(Quote(other.Original)).AppendLine();
                if (other.Translation.Length > 0)
                    result.Append(other.Revised ? "**另一篇的修订译文**　" : "**另一篇的译文**　")
                        .AppendLine(Plain(other.Translation)).AppendLine();
            }
            if (!string.IsNullOrWhiteSpace(note.Comment))
                result.Append("**我的笔记**　").AppendLine(Plain(note.Comment)).AppendLine();
            Attach(note.Markup);
            if (!string.IsNullOrWhiteSpace(note.Analysis))
                result.Append("**AI 解读（未经核实）**　").AppendLine(Plain(note.Analysis)).AppendLine();
        }

        if (snapshot.Glossary.Count > 0)
        {
            result.AppendLine("## 本文术语").AppendLine();
            foreach (var term in snapshot.Glossary)
                result.Append("- ").Append(Plain(term.Source)).Append(" → ").AppendLine(Plain(term.Target));
        }
        return result.ToString().TrimEnd() + "\n";
    }

    private static string Quote(string value) =>
        Plain(value).ReplaceLineEndings("\n> ");

    private static string Plain(string value) => MarkdownFragment(value.Trim());

    // 公式中的 p<0.05、\![x]、[a,b](x) 不能按 HTML 或 Markdown 链接重写。
    // 文字和图注不生成可加载的远程图片。应用自建的相对图片链接在外层单独写入。
    public static string MarkdownFragment(string value)
    {
        if (!value.Contains('<') && !value.Contains("![", StringComparison.Ordinal) &&
            !value.Contains("](", StringComparison.Ordinal)) return value;
        var result = new StringBuilder(value.Length);
        foreach (var part in MathTextParser.ParseForDisplay(value))
        {
            if (part.Kind == MathTextKind.Text)
            {
                result.Append(part.Source.Replace("<", "&lt;", StringComparison.Ordinal)
                    .Replace("![", @"\![", StringComparison.Ordinal)
                    .Replace("](", @"]\(", StringComparison.Ordinal));
                continue;
            }
            var source = part.Source;
            for (var i = 0; i < source.Length; i++)
            {
                var current = source[i];
                var next = i + 1 == source.Length ? '\0' : source[i + 1];
                if (current == '<' && (char.IsAsciiLetter(next) || next is '/' or '!' or '?'))
                    result.Append(@"\lt ");
                else if (current == '!' && next == '[' && (i == 0 || source[i - 1] != '\\'))
                    result.Append(@"\!");
                else result.Append(current);
            }
        }
        return result.ToString();
    }
}
