using System.Text.RegularExpressions;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;

namespace LightTranslate.Infrastructure.Reading;

// 摘要只在本地提取有限的特征。用户批注、译文、收藏状态、参考文献不作为分类依据。
public sealed record TopicFeatures(string[] Title,string[] Terms,string Subject,string Evidence,string PaperTitle);

internal static class SmartTopics
{
    private static readonly Regex Token=new(@"[a-z][a-z0-9]{2,}|[\u4e00-\u9fff]{2,}",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly HashSet<string> Stop=new(("the and for that with this from are was which have into across under " +
        "via new our paper research study results method methods model models data using approach based show can their " +
        "these used other when how than two also more between through work has out all design proposed present abstract " +
        "introduction demonstrate performance task tasks author authors analysis evaluating toward towards").Split(' '));

    private static IEnumerable<string> Keywords(string text)
    {
        foreach (Match match in Token.Matches(text))
        {
            var word=match.Value;
            if (word[0]<'\u4e00') { if (word.Length<40 && !Stop.Contains(word)) yield return word; }
            else for (var i=1;i<word.Length;i++) yield return word.Substring(i-1,2);
        }
    }

    // 专门主题需要同时有任务和领域信号，避免仅凭标题中的 model、image 或 medical 误分。
    private static readonly (string Name,string[] Concepts)[] Rules=
    [
        ("医学视觉问答",["医学","视觉问答"]),
        ("医学报告生成",["医学","报告生成"]),
        ("医疗大模型",["医学","语言模型"]),
        ("心电与心血管",["心电"]),
        ("医学影像",["医学","影像"]),
        ("推测解码",["推测解码"]),
        ("模型推理加速",["推理加速"]),
        ("视觉语言模型",["视觉语言"]),
        ("检索增强生成",["检索增强"]),
        ("自然语言处理",["语言处理"]),
        ("大语言模型",["语言模型"]),
        ("计算机视觉",["计算机视觉"]),
        ("机器学习",["机器学习"])
    ];
    private static readonly Dictionary<string,string> Patterns=new()
    {
        ["医学"]=@"\b(?:clinical|clinician[s]?|medical|radiolog\w+|biomedical|diagnos\w+|healthcare|patient[s]?|physician[s]?|pathology|disease[s]?)\b|临床|医学|医疗|诊断|患者|放射学",
        ["语言模型"]=@"\b(?:llms?|mllms?|large language models?|language models?|chatgpt|gpt [345]|llama)\b|大语言模型|大模型|语言模型",
        ["视觉问答"]=@"\b(?:vqa|medvqa|visual question answering)\b|视觉问答|图像问答",
        ["报告生成"]=@"\b(?:radiology |radiological |medical )?report generation\b|影像报告生成|医学报告生成",
        ["影像"]=@"\b(?:imaging|image[s]?|x rays?|radiograph\w*|ct|mri|ultrasound|tomography|segmentation|cxr)\b|影像|超声|图像|分割|核磁",
        ["心电"]=@"\b(?:ecg|ekg|electrocardiogra\w+|echocardiogra\w+|cardiovascular)\b|心电|心血管|超声心动",
        ["推测解码"]=@"\b(?:speculative decoding|speculative sampling|speculative generation)\b|推测解码|投机采样|投机解码",
        ["推理加速"]=@"\b(?:kv cache|key value cache|inference acceleration|efficient inference|accelerating inference)\b|推理加速|推理优化",
        ["视觉语言"]=@"\b(?:vision language|visual language|multimodal large language|vlms?|mllms?|visual question answering)\b|视觉语言|多模态大模型|视觉问答",
        ["检索增强"]=@"\bretrieval augmented (?:generation|language)\b|检索增强生成",
        ["语言处理"]=@"\b(?:natural language processing|machine translation|named entity recognition|text summarization)\b|自然语言处理|机器翻译|命名实体识别",
        ["计算机视觉"]=@"\b(?:computer vision|object detection|image segmentation|image classification|vision transformers?)\b|计算机视觉|目标检测|图像分割|图像分类",
        ["机器学习"]=@"\b(?:reinforcement learning|deep learning|machine learning|self supervised learning|federated learning)\b|强化学习|机器学习|深度学习|联邦学习"
    };
    private static readonly Dictionary<string,Regex> Concepts=Patterns.ToDictionary(k=>k.Key,
        k=>new Regex(k.Value,RegexOptions.CultureInvariant|RegexOptions.NonBacktracking));

    public static TopicFeatures Extract(string title,DocumentLayout? layout)
    {
        var front=layout?.Blocks.Where(b=>b.PageNumber<=2).Take(60).ToArray()??[];
        var summary=front.Where(b=>b.Kind is DocumentBlockKind.Abstract or DocumentBlockKind.Keywords).Take(5).ToArray();
        if (summary.Length==0) summary=front.Where(b=>b.Kind==DocumentBlockKind.Body && b.Text.Length>60).Take(3).ToArray();
        static string Clean(string s,int limit)=>s[..Math.Min(limit,s.Length)].ToLowerInvariant()
            .Replace('_',' ').Replace('-',' ').Replace('‑',' ').Replace('–',' ');
        var paperTitle="";
        if (layout is {Kind:DocumentKind.Pdf} && title==Path.GetFileNameWithoutExtension(layout.SourcePath) &&
            ReadingGuide.VisibleBlocks(layout).FirstOrDefault() is
                { Kind:DocumentBlockKind.Title or DocumentBlockKind.Heading, PageNumber:1, Text.Length:>=8 and <=410 } heading &&
            !AcademicParagraphs.IsAbstract(heading.Text))
            paperTitle=heading.Text;
        var name=Clean(title+" "+paperTitle+" "+front.FirstOrDefault(b=>b.Kind==DocumentBlockKind.Title)?.Text,512);
        var excerpt=Clean(string.Join(" ",summary.Select(b=>b.Text)),4200);
        var found=new Dictionary<string,string>();
        foreach (var (key,pattern) in Concepts)
        {
            var match=pattern.Match(name);
            if (!match.Success) match=pattern.Match(excerpt);
            if (match.Success) found[key]=match.Value;
        }
        var rule=Rules.FirstOrDefault(r=>r.Concepts.All(found.ContainsKey));
        var why=rule.Concepts==null ? "" : string.Join("、",rule.Concepts.Select(c=>found[c]));
        return new(Keywords(name).Distinct().Take(32).ToArray(),
            Keywords(excerpt).GroupBy(x=>x).OrderByDescending(g=>g.Count()).Take(56).Select(g=>g.Key).ToArray(),
            rule.Name??"",why,paperTitle);
    }

    // 用人工归类的论文作样例。标题词权重更高，至少三项重合且不与其他方向近似打平才沿用。
    public static LibraryItem[] Arrange(LibraryItem[] items,IEnumerable<string> names)
    {
        var known=items.Where(i=>!i.IsNotebook && !i.Archived && i.Topic.Length>0).ToArray();
        var topics=known.Select(i=>i.Topic).Concat(names).Distinct().Where(n=>n.Length>=2)
            .Select(n=>(Name:n,Keys:Keywords(n.ToLowerInvariant()).Distinct().ToArray())).ToArray();
        var examples=known.Where(i=>i.Features!=null).Select(i=>(i.Topic,Weights:Vector(i.Features!))).ToArray();
        return items.Select(Classify).ToArray();

        static Dictionary<string,double> Vector(TopicFeatures f)
        {
            var v=f.Terms.Distinct().ToDictionary(t=>t,_=>1d);
            foreach(var t in f.Title) v[t]=3;
            var norm=Math.Sqrt(v.Values.Sum(x=>x*x));
            foreach (var t in v.Keys) v[t]/=norm;
            return v;
        }
        LibraryItem Classify(LibraryItem item)
        {
            if (item.IsNotebook || item.Topic.Length>0 || item.TopicPinned || item.Features is not { } f) return item;
            var vector=Vector(f);
            var literal=topics.Where(t=>t.Keys.Length>0 && t.Keys.All(vector.ContainsKey))
                .OrderByDescending(t=>t.Name.Length).FirstOrDefault();
            if (literal.Name!=null)
                return item with { SmartTopic=literal.Name,SmartReason="题名或摘要匹配已有分类名称" };
            var scores=new Dictionary<string,double>();
            foreach(var (topic,example) in examples)
            {
                if (!f.Title.Any(example.ContainsKey)) continue;
                var count=0;var score=0d;
                foreach(var (term,value) in vector)
                    if(example.TryGetValue(term,out var weight)) { score+=value*weight;count++; }
                if (count>=3 && score>=.35) scores[topic]=Math.Max(score,scores.GetValueOrDefault(topic));
            }
            var best=scores.OrderByDescending(x=>x.Value).Take(2).ToArray();
            if (best.Length>0 && best[0].Value>=.45 && (best.Length==1 || best[0].Value-best[1].Value>.08))
                return item with { SmartTopic=best[0].Key,SmartReason="与此分类中手工整理的文献用词相近" };
            if (f.Subject.Length==0) return item;
            var existing=topics.FirstOrDefault(t=>t.Name.Replace("医学","医疗")==f.Subject.Replace("医学","医疗"));
            return item with { SmartTopic=existing.Name??f.Subject,SmartReason="命中主题词　"+f.Evidence };
        }
    }
}
