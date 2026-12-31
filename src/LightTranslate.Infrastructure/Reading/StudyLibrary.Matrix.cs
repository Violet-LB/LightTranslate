using LightTranslate.Core.Reading;

namespace LightTranslate.Infrastructure.Reading;

public sealed partial class StudyLibrary
{
    private string MatrixFile(Guid paper) => Path.Combine(_root, paper.ToString("N"), "figures.data");
    private string MatrixNotes(Guid paper) => Path.Combine(_root, paper.ToString("N"), "figure-notes.data");

    // 扫描书库和保存进度只读取轻量索引。点开证据或生成笔记时才解密图像。
    public PaperRecord ResolveReview(Guid id, PaperRecord record)
    {
        lock (_gate)
        {
            if (record.Evidence.Count == 0) return record;
            var needPictures = record.Evidence.Any(s => s.WithImage && s.Material.Image is null);
            var needNotes = record.Evidence.Any(s => s.Material.Markup == null && s.WithMarkup) ||
                record.Evidence.Any(s => s.Material.Markup == null) && File.Exists(MatrixNotes(id));
            if (!needPictures && !needNotes) return record;
            var pictures = needPictures ? Read<Dictionary<Guid, byte[]>>(MatrixFile(id)) : null;
            var marks = needNotes ? Read<Dictionary<Guid, MarginMarkup>>(MatrixNotes(id)) : null;
            CellEvidence Restore(CellEvidence pin)
            {
                var material = pin.Material;
                if (pin.WithImage && material.Image == null)
                {
                    if (pictures?.GetValueOrDefault(pin.Key) is not { Length: > 0 } image)
                        throw new InvalidDataException("一条图像证据无法恢复，请重新关联。");
                    material = material with { Image = image };
                }
                if (material.Markup == null && marks?.GetValueOrDefault(pin.Key) is { } note)
                    material = material with { Markup = note };
                if (pin.WithMarkup && material.Markup == null || material.Markup?.IsValid() == false)
                    throw new InvalidDataException("一条证据的配图或标记无法恢复，请重新关联。");
                return pin with { Material = material, WithMarkup = material.Markup is { IsEmpty: false } };
            }
            return record with
            {
                Evidence = record.Evidence.Select(Restore).ToArray()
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
            // 配图可能来自正文，没有原始裁图。单独存放，翻页更新索引时不用重新写入位图。
            var noteFile = MatrixNotes(id);
            var oldNotes = item.Review?.Evidence.Where(p => p.WithMarkup).Select(p => p.Key).ToHashSet() ?? [];
            var newNotes = value.Evidence.Where(p => p.WithMarkup || p.Material.Markup is { IsEmpty: false })
                .Select(p => p.Key).ToHashSet();
            Dictionary<Guid, MarginMarkup>? marks = null;
            if (!oldNotes.SetEquals(newNotes))
            {
                marks = File.Exists(noteFile) ? Read<Dictionary<Guid, MarginMarkup>>(noteFile) : [];
                foreach (var pin in value.Evidence.Where(p => newNotes.Contains(p.Key)))
                {
                    var markup = marks.GetValueOrDefault(pin.Key) ?? pin.Material.Markup;
                    if (markup is not { IsEmpty: false } || !markup.IsValid())
                        throw new InvalidDataException("证据中的配图不可用，请重新选择。");
                    marks[pin.Key] = markup;
                }
                if (newNotes.Except(oldNotes).Any()) Write(noteFile, marks, default);
            }
            var next = value with { Revision = Guid.NewGuid() };
            var light = next with { Evidence = next.Evidence.Select(p => p with
                { WithMarkup = newNotes.Contains(p.Key), Material = p.Material with { Image = null, Markup = null } }).ToArray() };
            Write(Index(id), item with { Review = light }, default);
            if (marks != null && oldNotes.Except(newNotes).Any())
            {
                try { Write(noteFile, marks.Where(p => newNotes.Contains(p.Key)).ToDictionary(), default); }
                catch (Exception e) when (StorageError(e)) { /* 新索引已生效，旧附件不再可见。 */ }
            }
            if (pictures != null && oldKeys.Except(currentKeys).Any())
            {
                try { Write(file, pictures.Where(p => currentKeys.Contains(p.Key)).ToDictionary(), default); }
                catch (Exception e) when (StorageError(e)) { /* 索引已保存。清理失败时只会保留已加密的冗余数据。 */ }
            }
            return next;
        }
    }
}
