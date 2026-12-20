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
    public string ProgramTitle => _batchScript is { } script ? $"{script.Name}  /  v{script.Version}    脚本" : CatalogAvailable ? _catalogState.Active.Program.Label : "发布目录异常 · 只读历史";
    public string Limit => _batchScript is { } script ? script.Digest[..12] : CatalogAvailable ? _catalogState.Active.Program.LimitText : "禁止运行";

    public TimelineEntry[] ActiveFlow
    {
        get
        {
            if (_batchScript is { } script) return [new("创建设备会话",script.Source.FileName(0)), new("逐项执行",script.Source.FileName(2)),
                new("测试项计算",script.Source.FileName(1)), new("保存记录及报告")];
            if (!CatalogAvailable) return [new("发布目录异常","请检查程序版本")];
            var p = _catalogState.Active.Program;
            var steps = new List<TimelineEntry> { new("模拟上电与回读确认") };
            if (p.Readback) steps.Add(new("电压读回"));
            steps.AddRange((p.Items ?? []).Select(item => new TimelineEntry(AdditionalSteps.Label(item))));
            steps.Add(new("波形采集", "256 点    100 μs"));
            steps.Add(new("统计分析", AdditionalSteps.WindowLabel(p.Window)));
            if (p.UsesLoad) steps.Add(new("模拟阻性负载", $"{p.Resistance} Ω"));
            steps.Add(new("判定与报告"));
            return steps.ToArray();
        }
    }

    public TimelineEntry[] DraftFlow { get; private set; } = [];
    public string ActiveRules
    {
        get
        {
            if (ScriptMode) return "由已发布流程逐项指定";
            if (!CatalogAvailable) return "禁止运行";
            var p = _catalogState.Active.Program;
            return $"RMS    ≤ {p.Limit:F3} V" + FormatLimits(p.Limits ?? []);
        }
    }

    private static string FormatLimits(MeasurementLimit[] limits) => string.Concat(limits.Select(item =>
    {
        var m = Metric.All.Single(m => m.Id == item.Id);
        return $"\n{m.Label}    [{item.Low:G}, {item.High:G}] {m.Unit}";
    }));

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
            OnPropertyChanged(nameof(ActiveFlow));
            OnPropertyChanged(nameof(ActiveRules));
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
    [Observable] private string _comparison = "";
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
        _limits = program.Limits ?? [];
        _resistance = program.Resistance;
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
        var capture = new List<TimelineEntry> {new("模拟上电与清理登记")};
        if (Readback) capture.Add(new("电压读回"));
        capture.AddRange(_items.Select((item, i) => new TimelineEntry(AdditionalSteps.Label(item),
            Selected:i == _selectedItem, Open:() => { _selectedItem = i; DescribeChange(); })));
        capture.Add(new("波形采集","raw    count"));
        string load = _limits.Any(l => l.Id is "current" or "power") ? $"模拟阻性负载    {_resistance} Ω" : "";
        var analysis = new TimelineEntry("统计分析", WindowLabel + "\n输出 RMS 与分析附件" +
            (load == "" ? "" : "\n" + load) + FormatLimits(_limits));
        DraftFlow = [new("采集资源组", $"{capture.Count} 步", Children: capture.ToArray()),analysis];
        OnPropertyChanged(nameof(DraftFlow));
        Flow = string.Join("\n", capture.Append(analysis).Select(s => s.Title + "    " + s.Detail));
        Comparison = CompareLimits(current, _limits, _resistance.ToString(CultureInfo.InvariantCulture));
        ChangeSummary += $"\n附加判定  {current.Limits?.Length ?? 0} → {_limits.Length} 项";
    }

    private string CompareLimits(ProductProgram current, IEnumerable<MeasurementLimit> draft, string resistance)
    {
        var comparison = $"已发布  v{current.Version}    →    当前草稿\n\nRMS 上限    {current.Limit:G} → {DraftLimit} V";
        foreach (var m in Metric.All)
        {
            string Range(IEnumerable<MeasurementLimit>? limits) => limits?.FirstOrDefault(l => l.Id == m.Id) is { } l
                ? $"[{l.Low:G}, {l.High:G}] {m.Unit}" : "关闭";
            comparison += $"\n\n{m.Label}    {Range(current.Limits)} → {Range(draft)}";
        }
        return comparison + $"\n\n标称阻值    {current.Resistance} → {resistance} Ω";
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
                draft = new(_product, _catalogState.Latest(_product).Program.Version + 1, value, Readback, _items.ToArray(), _sampleWindow, _limits, _resistance);
            }
            _catalogState = _catalog.Save(_catalogState, _product, draft);
            if (ScriptMode) ActivateScript(null);
            OnPropertyChanged(nameof(ProgramTitle));
            OnPropertyChanged(nameof(Limit));
            OnPropertyChanged(nameof(ActiveFlow));
            OnPropertyChanged(nameof(ActiveRules));
            ResetBatch();
            LoadProduct(_product);
            EngineeringStatus = $"已启用  {ProgramTitle}   ·   {Limit}";
        }
        catch (Exception e) { EngineeringStatus = e.Message; }
    }
}
