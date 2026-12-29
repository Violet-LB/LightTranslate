using System.Text.RegularExpressions;

namespace LightTranslate.Infrastructure.Reading;

public sealed partial record LibraryItem
{
    // 仅用文件名中明确写出的年份和会议缩写做临时分组。不改标题、路径或用户设置的研究方向。
    private static readonly Regex Venue = new(
        @"(?:^|[ _.-])(?<year>20\d{2})[ _.-]+(?<venue>ACL|EMNLP|NAACL|COLING|EACL|AAAI|IJCAI|NeurIPS|ICML|ICLR|CVPR|ICCV|ECCV|MICCAI|KDD|SIGIR|WWW|MIDL|ISBI|TMI|TPAMI)(?:[ _.-]|$)",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);

    public string SourceGroup
    {
        get
        {
            if (IsNotebook) return "";
            var match=Venue.Match(Path.GetFileNameWithoutExtension(Location));
            if (!match.Success) match=Venue.Match(Title);
            return match.Success ? match.Groups["venue"].Value.ToUpperInvariant()+" · "+match.Groups["year"].Value : "";
        }
    }
    public TopicFeatures? Features { get; init; }
    public bool TopicPinned { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public string SmartTopic { get; init; } = "";
    [System.Text.Json.Serialization.JsonIgnore] public string SmartReason { get; init; } = "";
    public string CategoryLine=>SmartTopic.Length>0 ? "智能 · "+Category : Category;
    public string CategoryHint=>SmartTopic.Length>0 ? SmartReason+"。拖入其他分类可更正。" : Category;
    public string ShelfGroup => Category!="未分类" ? Category : SourceGroup is {Length:>0} source ? source : Category;
    public string ShelfTitle => Features?.PaperTitle is { Length:>0 } name && !IsCopy ? name :
        !IsNotebook && Title.Contains('_') && !Title.Contains(' ') ? Title.Replace('_',' ') : Title;
}

public sealed partial class StudyLibrary
{
    // 旧文献首次浏览时在内存中补算。分类建议是视图数据，不回写原件或旧版存档。
    private readonly Dictionary<Guid,(Guid Version,TopicFeatures Features)> _legacyFeatures=[];
    public LibraryItem[] Catalog()
    {
        var entries=List().ToArray();
        for (var i=0;i<entries.Length;i++)
        {
            var item=entries[i];
            if (item.IsNotebook || item.Features!=null || item.TopicPinned) continue;
            lock (_gate)
            {
                if (!_legacyFeatures.TryGetValue(item.Id,out var cached) || cached.Version!=item.Stamp)
                {
                    TopicFeatures features;
                    try { features=SmartTopics.Extract(item.Title,Load(item.Id).Paper?.Layout); }
                    catch(Exception error) when(StorageError(error)) { features=SmartTopics.Extract(item.Title,null); }
                    cached=_legacyFeatures[item.Id]=(item.Stamp,features);
                }
                entries[i]=item with { Features=cached.Features };
            }
        }
        string[] names;
        try { names=TopicNames(false); }
        catch(Exception e) when(StorageError(e)) { names=[]; }
        return SmartTopics.Arrange(entries,names);
    }

    // 空分类也要能在下一次启动时出现。已归类的旧文献仍以原有加密索引中的 Topic 为准。
    private string TopicPath(bool notebooks)=>Path.Combine(_root,notebooks?"notebook-topics.data":"paper-topics.data");

    public string[] TopicNames(bool notebooks)
    {
        lock (_gate)
        {
            var path=TopicPath(notebooks);
            return File.Exists(path) ? Read<string[]>(path) : [];
        }
    }

    public void CreateTopic(bool notebooks,string name)
    {
        name=name.Trim();
        if (name.Length is 0 or >64 || name.Any(char.IsControl) || name is "未分类" or "全部文献" or "全部笔记" or "恢复智能分类")
            throw new InvalidDataException("请换一个 1 至 64 字的分类名。");
        lock (_gate)
        {
            var names=TopicNames(notebooks);
            if (names.Contains(name,StringComparer.OrdinalIgnoreCase)) return;
            Write(TopicPath(notebooks),names.Append(name).ToArray(),default);
        }
    }
}
