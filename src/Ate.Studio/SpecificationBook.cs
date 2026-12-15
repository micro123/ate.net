using System.Globalization;
using System.Text.Json;
using Ate.Scripts;

namespace Ate;

// Shared library entries are copied explicitly. The Engine only sees the local
// definitions in lab.json. Reads and imports never follow external references.
internal sealed class SharedItems(string storage)
{
    private string FileName => Path.Combine(storage, "test-items.json");

    internal LibraryItem[] Read()
    {
        if (!File.Exists(FileName)) return [];
        if (new FileInfo(FileName).Length > 512 * 1024) throw new InvalidDataException("共享库文件过大。");
        var entries = JsonSerializer.Deserialize<LibraryItem[]>(File.ReadAllText(FileName), LabPlan.Format);
        if (entries is not { Length: <= 256 }) throw new InvalidDataException("共享库最多 256 项。");
        var names = new HashSet<string>();
        foreach (var item in entries)
        {
            if (item == null || !names.Add(item.Name)) throw new InvalidDataException("共享库含空项或同名项。");
            item.Validate();
        }
        return entries;
    }

    internal void Save(LibraryItem item)
    {
        item.Validate();
        Directory.CreateDirectory(storage);
        using var guard = new FileStream(FileName + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var entries = Read().Where(x => x.Name != item.Name).Append(item).OrderBy(i => i.Name, StringComparer.Ordinal).ToArray();
        if (entries.Length > 256) throw new InvalidDataException("共享库最多 256 项。");
        string temp = FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(entries, LabPlan.Format));
            File.Move(temp, FileName, true);
        }
        finally { File.Delete(temp); }
    }
}

internal static class SpecificationBook
{
    internal static double Number(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? number : throw new InvalidDataException("需要有限数值，请使用小数点。");

    internal static LabPlan UpdateItem(LabPlan source, LibraryItem item, int index = -1, bool delete = false)
    {
        var items = source.Library.ToList();
        if (index < 0 && !delete) items.Add(item);
        else
        {
            if (index < 0 || index >= items.Count) throw new InvalidDataException("请选择工程测试项。");
            var old = items[index];
            if (source.Sequence.Any(s => s.Item == old.Name) || source.Products?.Any(p => p.Limits.ContainsKey(old.Name)) == true)
            {
                if (delete || item.Name != old.Name) throw new InvalidDataException($"测试项 {old.Name} 已被序列或产品引用。");
                if (old.Unit != item.Unit) throw new InvalidDataException($"测试项 {old.Name} 单位冲突，请先移除既有限值。");
            }
            if (delete) items.RemoveAt(index);
            else items[index] = item;
        }
        var result = source with { Library = items.ToArray() };
        result.Validate();
        return result;
    }

    internal static LabPlan Batch(LabPlan source, string text)
    {
        var products = (source.Products ?? []).Select(p => p with { Limits = new(p.Limits) }).ToArray();
        var cells = new HashSet<(string, string)>();
        if (text.Length > 131072) throw new InvalidDataException("批量输入过长。");
        int line = 0;
        foreach (var row in text.Split('\n'))
        {
            ++line;
            if (string.IsNullOrWhiteSpace(row)) continue;
            try
            {
                var fields = row.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length != 5) throw new InvalidDataException("每行填写 产品 测试项 下限 上限 单位。");
                var targets = products.Where(p => fields[0] == "*" || p.Product == fields[0]).ToArray();
                if (targets.Length == 0) throw new InvalidDataException("未找到产品 " + fields[0]);
                var item = source.Library.SingleOrDefault(i => i.Name == fields[1])
                    ?? throw new InvalidDataException("未找到测试项 " + fields[1]);
                var limits = new Limits(Number(fields[2]), Number(fields[3]), fields[4]);
                item.CheckLimits(limits, "产品矩阵");
                foreach (var product in targets)
                {
                    if (!cells.Add((product.Product, item.Name))) throw new InvalidDataException("重复指定 " + product.Product + " / " + item.Name);
                    product.Limits[item.Name] = limits;
                }
            }
            catch (InvalidDataException ex) { throw new InvalidDataException($"第 {line} 行    {ex.Message}", ex); }
        }
        if (cells.Count == 0) throw new InvalidDataException("请输入至少一条规格。");
        var result = source with { Products = products };
        result.Validate();
        return result;
    }
}
