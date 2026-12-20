using Ate.Scripts;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed record SpecItemRow(int Id, string Origin, string Category, string Name, string Action,
    string Unit, string ArgumentRange, string ResultRange, LibraryItem Item)
{
    public string DeviceCommand => Item.Role + "." + Item.Command;
    public string Method => Item.Method;
}
public sealed record MatrixRow(int Id, string Name, string Unit, string Active, string Second, string Third);

public sealed partial class ConsoleViewModel
{
    [Observable] private int _specItemId;
    [Observable] private string _itemCategory = "电气";
    [Observable] private string _specName = "输出电压";
    [Observable] private string _specRole = "meter";
    [Observable] private string _specCommand = "read";
    [Observable] private string _specMethod = "identity";
    [Observable] private string _specUnit = "V";
    [Observable] private string _argMin = "0";
    [Observable] private string _argMax = "0";
    [Observable] private string _outputMin = "";
    [Observable] private string _outputMax = "";
    [Observable] private string _specInfo = "";
    [Observable] private bool _editingProduct;
    [Observable] private string _matrixTitle = "";
    [Observable] private string _matrixProduct = "";
    [Observable] private string _matrixNominal = "";
    [Observable] private string _matrixResistance = "";
    [Observable] private int _matrixId;
    [Observable] private string _matrixDraft = "";
    private int _productIndex;
    private ScriptProject? _specSource;
    private LibraryItem[] _shared = [];
    private string? _sharedError;
    public SpecItemRow[] SpecItems { get; private set; } = [];
    public MatrixRow[] MatrixRows { get; private set; } = [];
    private static string Invariant(double n) => n.ToString("G", System.Globalization.CultureInfo.InvariantCulture);
    private static string Interval(double min, double max) => $"[{Invariant(min)}, {Invariant(max)}]";

    [Command] private void ShowSpecifications()
    {
        ReloadShared();
        DockRequested?.Invoke("@specifications");
    }

    internal void InspectItemAt(int index) => StudioAction(() =>
    {
        ShowSpecifications();
        if (index >= 0) SpecItemId = index + 1;
    });

    [Command] private void ReloadShared()
    {
        _sharedError = null;
        try { _shared = new SharedItems(_storage).Read(); }
        catch (Exception ex)
        {
            _shared = [];
            _sharedError = "共享库无法读取    " + ex.Message;
        }
        RefreshSpecifications(true);
    }

    private void RefreshSpecifications(bool force = false)
    {
        if (_scripts == null || (!force && _specSource?.Lab == _scripts.Lab && _specSource != null)) return;
        _specSource = _scripts;
        try
        {
            var lab = CurrentLab();
            var items = lab.Library.Select((item, i) => ItemRow(item, i + 1))
                .Concat(_shared.Select((item, i) => ItemRow(item, i + 65)));
            SpecItems = items.OrderBy(i => i.Id >= 65).ThenBy(i => i.Category, StringComparer.Ordinal).ToArray();
            SpecInfo = _sharedError ?? $"工程  {lab.Library.Length} 项    /    共享  {_shared.Length} 项    ·    序列使用工程副本    ·    当前产品  {lab.Product}";
            BuildMatrix(lab);
        }
        catch (InvalidDataException e)
        {
            SpecItems = [];
            MatrixRows = [];
            SpecInfo = e.Message;
            MatrixTitle = "请先修复 lab.json";
            OnPropertyChanged(nameof(MatrixRows));
        }
        OnPropertyChanged(nameof(SpecItems));
        if (SpecItemId == 0 || !SpecItems.Any(i => i.Id == SpecItemId)) SpecItemId = SpecItems.FirstOrDefault()?.Id ?? 0;
        SelectSpecItem();
    }

    private static SpecItemRow ItemRow(LibraryItem item, int id) => new(id, id >= 65 ? "共享" : "工程",
        item.Category ?? "未分类", item.Name, $"{item.Role}.{item.Command} → {item.Method}", item.Unit,
        Interval(item.Min, item.Max), item.ResultRange is { } range ? Interval(range.Low, range.High) : "未限定", item);

    private void SelectSpecItem()
    {
        if (SpecItems.FirstOrDefault(x => x.Id == SpecItemId)?.Item is not { } item) return;
        SpecName = item.Name;
        ItemCategory = item.Category ?? "";
        SpecRole = item.Role;
        SpecCommand = item.Command;
        SpecMethod = item.Method;
        SpecUnit = item.Unit;
        ArgMin = Invariant(item.Min);
        ArgMax = Invariant(item.Max);
        OutputMin = item.ResultRange == null ? "" : Invariant(item.ResultRange.Low);
        OutputMax = item.ResultRange == null ? "" : Invariant(item.ResultRange.High);
    }

    [Command] private void AddSpecItem() => EditSpecItem("add");
    [Command] private void UpdateSpecItem() => EditSpecItem("edit");
    [Command] private void DeleteSpecItem() => EditSpecItem("delete");
    [Command] private void ImportSpecItem() => EditSpecItem("import");
    [Command] private void ShareSpecItem() => StudioAction(() =>
    {
        var item = CurrentLab().Library.ElementAtOrDefault(SpecItemId - 1)
            ?? throw new InvalidDataException("请先选择工程中的定义。");
        new SharedItems(_storage).Save(item);
        ReloadShared();
        ScriptStatus = $"已共享 {item.Name}，其他工程需显式导入。";
    });

    private void EditSpecItem(string operation) => StudioAction(() =>
    {
        var source = CurrentLab();
        int index = SpecItemId - 1;
        LibraryItem item;
        if (operation == "import")
        {
            item = _shared.ElementAtOrDefault(SpecItemId - 65) ?? throw new InvalidDataException("请先选中共享项。");
            if (!new SharedItems(_storage).Read().Contains(item)) throw new InvalidDataException("共享项已变化，请刷新后再导入。");
            index = Array.FindIndex(source.Library, local => local.Name == item.Name);
        }
        else if (operation == "delete")
            item = source.Library.ElementAtOrDefault(index) ?? throw new InvalidDataException("请选择工程中的定义。");
        else
        {
            if (operation == "add") index = -1;
            else if (index < 0 || index >= source.Library.Length) throw new InvalidDataException("请选择工程中的定义。");
            Limits? bounds = OutputMin.Trim() == "" && OutputMax.Trim() == "" ? null :
                new(SpecificationBook.Number(OutputMin), SpecificationBook.Number(OutputMax), SpecUnit.Trim());
            item = new(SpecName.Trim(), SpecRole.Trim(), SpecCommand.Trim(), SpecMethod.Trim(), SpecUnit.Trim(),
                SpecificationBook.Number(ArgMin), SpecificationBook.Number(ArgMax),
                string.IsNullOrWhiteSpace(ItemCategory) ? null : ItemCategory.Trim(), bounds);
        }
        var next = SpecificationBook.UpdateItem(source, item, index, operation == "delete");
        ApplyLabDraft(next, $"已更新测试项库    {item.Name}");
        SpecItemId = index < 0 ? next.Library.Length : Math.Min(index + 1, next.Library.Length);
        SelectSpecItem();
    });

    private void BuildMatrix(LabPlan lab)
    {
        var products = lab.Products ?? [];
        _productIndex = Math.Clamp(_productIndex, 0, Math.Max(0, products.Length - 1));
        var current = products.ElementAtOrDefault(_productIndex);
        MatrixProduct = current?.Product ?? lab.Product;
        MatrixNominal = Invariant(current?.Nominal ?? lab.Nominal);
        MatrixResistance = Invariant(current?.Resistance ?? lab.Resistance);
        MatrixTitle = current == null ? "尚未创建产品" : $"{current.Product}    {_productIndex + 1} / {products.Length}";
        string Cell(string name, int offset)
        {
            if (offset >= products.Length) return "";
            var p = products[(_productIndex + offset) % products.Length];
            var value = p.Limits.TryGetValue(name, out var limit) ? Interval(limit.Low, limit.High) : "—";
            return $"{p.Product}    {value}";
        }
        MatrixRows = lab.Library.Select((i, n) =>
            new MatrixRow(n + 1, i.Name, i.Unit, Cell(i.Name, 0), Cell(i.Name, 1), Cell(i.Name, 2))).ToArray();
        OnPropertyChanged(nameof(MatrixRows));
        MatrixId = MatrixRows.Length == 0 ? 0 : Math.Clamp(MatrixId, 1, MatrixRows.Length);
    }

    private ProductSpec SpecProduct(LabPlan lab) => lab.Products?.ElementAtOrDefault(_productIndex) ??
        throw new InvalidDataException("请先建立产品。");

    [Command] private void RotateProduct() => StudioAction(() =>
    {
        var lab = CurrentLab();
        _productIndex = (_productIndex + 1) % Math.Max(1, lab.Products?.Length ?? 0);
        BuildMatrix(lab);
    });

    [Command] private void EditProduct() => EditingProduct = !EditingProduct;

    [Command] private void StoreProduct() => StudioAction(() =>
    {
        var lab = CurrentLab();
        var products = (lab.Products ?? []).ToList();
        int index = products.FindIndex(p => p.Product == MatrixProduct.Trim());
        var next = new ProductSpec(MatrixProduct.Trim(), SpecificationBook.Number(MatrixNominal),
            SpecificationBook.Number(MatrixResistance), index < 0 ? new() : products[index].Limits);
        if (index < 0) { index = products.Count; products.Add(next); }
        else products[index] = next;
        var updated = lab with { Products = products.ToArray() };
        ApplyLabDraft(updated, $"已保存产品预设 {next.Product}，套用后再执行。");
        _productIndex = index;
        EditingProduct = false;
        BuildMatrix(updated);
    });

    [Command] private void BatchSpecs() => StudioAction(() =>
    {
        var next = SpecificationBook.Batch(CurrentLab(), MatrixDraft);
        ApplyLabDraft(next, "已批量更新预设，点套用产品更新序列限值。");
        MatrixDraft = "";
    });

    [Command] private void CopyCell() => StudioAction(() =>
    {
        var lab = CurrentLab();
        var current = SpecProduct(lab);
        var item = lab.Library.ElementAtOrDefault(MatrixId - 1) ?? throw new InvalidDataException("请选择测试项。");
        var sample = lab.Sequence.FirstOrDefault(s => s.Item == item.Name);
        var limits = current.Limits.GetValueOrDefault(item.Name) ?? new Limits(sample?.Low ?? 0, sample?.High ?? 0);
        MatrixDraft = (MatrixDraft.TrimEnd() + "\n" +
            $"{current.Product} {item.Name} {Invariant(limits.Low)} {Invariant(limits.High)} {item.Unit}").TrimStart();
    });

    [Command] private void ClearCell() => StudioAction(() =>
    {
        var lab = CurrentLab();
        var product = SpecProduct(lab);
        var item = lab.Library.ElementAtOrDefault(MatrixId - 1) ?? throw new InvalidDataException("请选择测试项。");
        if (!product.Limits.Remove(item.Name)) throw new InvalidDataException("该产品没有覆盖此项。");
        ApplyLabDraft(lab, "已清除产品预设中的单元格，序列现有限值保留。");
    });

    [Command] private void ActivateProduct() => StudioAction(() =>
    {
        var lab = CurrentLab();
        string name = SpecProduct(lab).Product;
        ApplyLabDraft(lab.ApplyProduct(name), $"已套用 {name}，未指定的单元格保留步骤原值。");
    });
}
