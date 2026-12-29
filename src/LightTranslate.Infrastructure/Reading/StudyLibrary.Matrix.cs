using LightTranslate.Core.Reading;

namespace LightTranslate.Infrastructure.Reading;

public sealed partial class StudyLibrary
{
    private string MatrixFile(Guid paper) => Path.Combine(_root, paper.ToString("N"), "figures.data");

    // 扫描书库和保存进度只读取轻量索引。点开证据或生成笔记时才解密图像。
    public PaperRecord ResolveReview(Guid id, PaperRecord record)
    {
        lock (_gate)
        {
            if (!record.Evidence.Any(s => s.WithImage && s.Material.Image is null)) return record;
            var pictures = Read<Dictionary<Guid,byte[]>>(MatrixFile(id));
            return record with
            {
                Evidence = record.Evidence.Select(s => !s.WithImage || s.Material.Image != null ? s :
                    pictures.TryGetValue(s.Key, out var bytes) && bytes.Length > 0 ?
                        s with { Material = s.Material with { Image = bytes } } :
                        throw new InvalidDataException("一条图像证据无法恢复，请重新关联。")).ToArray()
            };
        }
    }

    public PaperRecord SaveReview(Guid id, PaperRecord value)
    {
        lock (_gate)
        {
            var item = ReadIndex(id);
            if (item.IsNotebook || value.Evidence.Any(c => c.Material.Paper != id || c.Field < 0 ||
                c.Field >= PaperRecord.Fields.Length || c.WithImage && c.Material.CropId == null))
                throw new InvalidDataException("请选择同一篇文献的证据。");
            if ((item.Review?.Revision ?? Guid.Empty) != value.Revision)
                throw new InvalidDataException("另一窗口已修改对比记录，当前输入仍保留在这里，请先核对。");
            var oldKeys = item.Review?.Evidence.Where(p => p.WithImage).Select(p => p.Key).ToHashSet() ?? [];
            var currentKeys = value.Evidence.Where(p => p.WithImage).Select(p => p.Key).ToHashSet();
            var changed = !oldKeys.SetEquals(currentKeys);
            var file = MatrixFile(id);
            Dictionary<Guid,byte[]>? pictures = null;
            if (changed)
            {
                pictures = oldKeys.Count > 0 ? Read<Dictionary<Guid,byte[]>>(file) : [];
                foreach (var pin in value.Evidence.Where(p => p.WithImage && !oldKeys.Contains(p.Key)))
                    pictures[pin.Key] = pin.Material.Image is { Length: > 0 } image ? image :
                        throw new InvalidDataException("原图不可用，请重新选择。");
                // 先保证旧索引和新索引需要的图片都在磁盘，再原子切换索引。
                if (currentKeys.Except(oldKeys).Any()) Write(file, pictures, default);
            }
            var next = value with { Revision = Guid.NewGuid() };
            var light = next with { Evidence = next.Evidence.Select(p => p with
                { Material = p.Material with { Image = null } }).ToArray() };
            Write(Index(id), item with { Review = light }, default);
            if (pictures != null && oldKeys.Except(currentKeys).Any())
            {
                try { Write(file, pictures.Where(p => currentKeys.Contains(p.Key)).ToDictionary(), default); }
                catch (Exception e) when (StorageError(e)) { /* 索引已保存。清理失败时只会保留已加密的冗余数据。 */ }
            }
            return next;
        }
    }
}
