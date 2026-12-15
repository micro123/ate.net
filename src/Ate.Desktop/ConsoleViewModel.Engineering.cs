using System.Globalization;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed partial class ConsoleViewModel
{
    private readonly ProgramCatalog _catalog;
    private CatalogState _catalogState;
    private string _product = "STD";
    private int _revision;
    public bool CatalogAvailable => _catalogState.Selected.Length > 0;
    public bool CanOperate => AtHome && CatalogAvailable;
    public string ProgramTitle => CatalogAvailable ? _catalogState.Active.Program.Label : "发布目录异常 · 只读历史";
    public string Limit => CatalogAvailable ? _catalogState.Active.Program.LimitText : "禁止运行";

    private bool CheckRevision()
    {
        try
        {
            var current = _catalog.Read();
            if (current.Revision == _catalogState.Revision && current.Active.Hash == _catalogState.Active.Hash) return true;
            _catalogState = current;
            ResetBatch();
            OnPropertyChanged(nameof(ProgramTitle));
            OnPropertyChanged(nameof(Limit));
            Message = "发布版本已变化，请核对后再次启动。";
        }
        catch (Exception error) { Message = "禁止启动。 " + error.Message; }
        return false;
    }
    [Observable] private string _draftLimit = "";
    [Observable] private bool _readback;
    [Observable] private string _engineeringTitle = "";
    [Observable] private string _changeSummary = "";
    [Observable] private string _engineeringStatus = "";
    [Observable] private string _flow = "";
    public event Action? HideKeyboard;

    [Command]
    private void Engineering()
    {
        if (!CanEngineer) return;
        try
        {
            if (!CheckRevision()) return;
            EngineeringOpen = true;
            LoadProduct(_catalogState.Selected);
        }
        catch (Exception e) { Message = e.Message; }
    }

    private void LoadProduct(string id)
    {
        _product = id;
        _revision = _catalogState.Latest(id).Program.Version;
        ShowRevision();
    }

    private void ShowRevision()
    {
        var release = _catalogState.Releases.Single(r => r.Program.Product == _product && r.Program.Version == _revision);
        if (release.Program.Validate() != release.Hash) throw new InvalidDataException("历史版本摘要不匹配。");
        var program = release.Program;
        EngineeringTitle = $"产品  {_product}     来源 v{program.Version}     当前 v{_catalogState.Latest(_product).Program.Version}";
        _items.Clear();
        _items.AddRange(program.Items ?? []);
        _selectedItem = 0;
        _sampleWindow = program.Window;
        DraftLimit = program.Limit.ToString(CultureInfo.InvariantCulture);
        Readback = program.Readback;
        DescribeChange();
        EngineeringStatus = "启用只选择最新发布版，草稿需发布后才会执行。";
    }

    private void DescribeChange()
    {
        var current = _catalogState.Latest(_product).Program;
        ChangeSummary = $"上限  {current.Limit:G} → {DraftLimit} V      读回  {(current.Readback ? "开" : "关")} → {(Readback ? "开" : "关")}";
        WindowLabel = "统计范围    " + AdditionalSteps.WindowLabel(_sampleWindow);
        Selection = _items.Count == 0 ? "选择测试项插入采集前，固定步骤不可删除。" :
            $"选择  {_selectedItem + 1} / {_items.Count}     {AdditionalSteps.Label(_items[_selectedItem])}    v1";
        ChangeSummary += $"\n附加项 {current.Items?.Length ?? 0} → {_items.Count}    {AdditionalSteps.WindowLabel(current.Window)} → {AdditionalSteps.WindowLabel(_sampleWindow)}";
        Flow = "主流程\n  ├  采集资源组\n  │    ├  模拟上电与清理登记\n" +
            (Readback ? "  │    ├  电压读回\n" : "") +
            string.Concat(_items.Select((item, i) => $"  │    ├  {(i == _selectedItem ? "▶" : " ")} {i+1}   {AdditionalSteps.Label(item)}\n")) +
            "  │    └  波形采集 → raw / count\n  └  统计分析 ← raw / count / 上限\n        输出 RMS 与分析附件    " + WindowLabel;
    }

    [Command] private void Std() => LoadProduct("STD");
    [Command] private void Plus() => LoadProduct("PLUS");
    [Command] private void Previous()
    {
        if (_revision == 1) { EngineeringStatus = "已到首版。"; return; }
        try { _revision--; ShowRevision(); }
        catch (Exception e) { _revision++; EngineeringStatus = e.Message; }
    }
    [Command] private void Publish() => ApplyProgram(true);
    [Command] private void Activate() => ApplyProgram(false);
    [Command] private void LeaveEngineering()
    {
        HideKeyboard?.Invoke();
        EngineeringOpen = false;
    }

    private void ApplyProgram(bool publish)
    {
        if (!Engineer || !EngineeringOpen || Busy) return;
        HideKeyboard?.Invoke();
        try
        {
            ProductProgram? draft = null;
            if (publish)
            {
                if (!decimal.TryParse(DraftLimit, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
                    || value is < .001m or > 100m || decimal.Round(value, 3) != value)
                    throw new InvalidDataException("上限应为 0.001 至 100 V，最多三位小数。");
                draft = new(_product, _catalogState.Latest(_product).Program.Version + 1, value, Readback, _items.ToArray(), _sampleWindow);
            }
            _catalogState = _catalog.Save(_catalogState, _product, draft);
            OnPropertyChanged(nameof(ProgramTitle));
            OnPropertyChanged(nameof(Limit));
            ResetBatch();
            LoadProduct(_product);
            EngineeringStatus = $"已启用  {ProgramTitle}   ·   {Limit}";
        }
        catch (Exception e) { EngineeringStatus = e.Message; }
    }
}
