using System.Diagnostics;
using SimpleSharp.Gui.Core;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Mvvm;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed partial class ConsoleViewModel : ObservableObject
{
    private readonly string _storage;
    private readonly IUiDispatcher _dispatcher;
    private readonly StationViewModel[] _stations;
    private StationViewModel? _editing;
    private CancellationTokenSource? _cancel;
    public Task Pending { get; private set; } = Task.CompletedTask;
    public BatchResult? LastBatch { get; private set; }
    public StationViewModel A => _stations[0];
    public StationViewModel B => _stations[1];
    public StationViewModel C => _stations[2];
    public StationViewModel D => _stations[3];
    public event Action<bool>? EditorChanged;

    public event Action? CloseRequested;
    public event Action? FitRequested;
    [Command] private void Fit() { if (HasTrace) FitRequested?.Invoke(); }
    [Observable] private bool _detailsOpen;
    [Observable] private bool _hasBatch;
    [Observable] private string _detailTitle = "";
    [Observable] private string _detailInfo = "";
    [Observable] private bool _hasTrace;
    [Observable] private bool _showItems;
    [Observable] private bool _wide;
    [Observable] private string _itemStatus = "";
    [Observable] private string _itemNames = "";
    [Observable] private string _itemValues = "";
    [Observable] private string _itemRules = "";
    [Observable] private string _itemNote = "";
    [Observable] private string _runTimings = "";
    [Observable] private string _failedItems = "";
    [Observable] private string _reviewToggle = "逐项判定";

    [Command] private void ToggleItems() => SetReviewPage(!ShowItems);
    private void SetReviewPage(bool items)
    {
        ShowItems = items;
        ReviewToggle = items ? "查看波形" : "逐项判定";
        if (DetailsOpen && (!items || Wide)) Fit();
    }
    [Observable] private ChartData _wave = new([]);
    [Observable] private bool _busy;
    [Observable] private bool _canStop;
    [Observable] private bool _hasReport;
    [Observable] private bool _editorOpen;
    [Observable] private string _editorLabel = "";
    [Observable] private string _draft = "";
    [Observable] private string _warning = "";
    [Observable] private string _message = "点按序列号可修改，或直接使用模拟编号开始测试。";
    [Observable] private string _mode = "正常仿真";
    [Observable] private string _progress = "等待启动";

    public ConsoleViewModel(string storage, IUiDispatcher dispatcher, bool engineer = true)
    {
        Engineer = engineer;
        _storage = storage;
        _catalog = new(storage);
        try { _catalogState = _catalog.Read(); }
        catch (Exception)
        {
            _catalogState = new(0, "", []);
            Message = "请检查 programs.json 后重新启动，仍可查看历史记录。";
        }
        PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(ConsoleCaption) or nameof(ConsoleLaunch) or nameof(ConsoleOrder)
                or nameof(ConsolePrefix) or nameof(ConsoleChecks)) PreviewConsole();
            if (change.PropertyName is nameof(ReportTitle) or nameof(ReportSize) or nameof(ReportDigits)) BuildPreview();
            if (change.PropertyName == nameof(ReportRow)) SelectReportRow();
            if (change.PropertyName == nameof(SpecItemId)) SelectSpecItem();
            if (change.PropertyName == nameof(VariableId)) SelectVariable();
            if (change.PropertyName == nameof(BindingId)) SelectBinding();
            if (change.PropertyName == nameof(ScriptSource)) UpdateScript();
            if (change.PropertyName == nameof(ScriptOutput)) ShowManagedOutput = false;
            if (change.PropertyName == nameof(BreakLine)) RememberLine();
            if (change.PropertyName == nameof(DebugRowId)) SelectDebugRow();
            if (change.PropertyName is nameof(Busy) or nameof(ProjectName) or nameof(StudioOpen) or nameof(SequenceOpen) or nameof(ManualConnected))
                UpdateCommands();
            if (change.PropertyName is nameof(DraftLimit) or nameof(Readback)) DescribeChange();
            if (change.PropertyName is nameof(HistoryOpen) or nameof(EditorOpen) or nameof(DetailsOpen) or nameof(Busy) or nameof(EngineeringOpen) or nameof(LineOpen) or nameof(DebugOpen) or nameof(LimitsOpen) or nameof(StudioOpen))
            {
                OnPropertyChanged(nameof(HomeVisible));
                OnPropertyChanged(nameof(AtHome));
                OnPropertyChanged(nameof(CanEngineer));
                OnPropertyChanged(nameof(CanOperate));
                OnPropertyChanged(nameof(PageTitle));
            }
        };
        _dispatcher = dispatcher;
        RefreshBindings(0);
        _stations = new[] { "A", "B", "C", "D" }.Select(id => new StationViewModel(this, id)).ToArray();
        if (!CatalogAvailable)
            foreach (var station in _stations) { station.Editable = false; station.Status = "禁用"; }
    }

    public void Edit(StationViewModel station)
    {
        if (!CanOperate) return;
        _editing = station;
        EditorLabel = $"工位 {station.Id}    /    产品序列号";
        Draft = station.Serial;
        Warning = "";
        EditorOpen = true;
        EditorChanged?.Invoke(true);
    }

    [Command]
    private void Accept()
    {
        if (_editing is null) return;
        string serial = Draft.Trim();
        if (serial.Length is 0 or > 48 || serial.Any(char.IsControl))
        { Warning = "请输入 1 至 48 个可打印字符。"; return; }
        if (_stations.Any(s => s != _editing && string.Equals(s.Serial, serial, StringComparison.OrdinalIgnoreCase)))
        { Warning = "本批次已有相同序列号，请重新输入。"; return; }
        if (_editing.Serial != serial)
        {
            _editing.Serial = serial;
            ResetBatch();
        }
        Dismiss();
    }

    [Command]
    private void Dismiss()
    {
        EditorChanged?.Invoke(false);
        EditorOpen = false;
        _editing = null;
    }

    private bool _disconnect;
    private LoadFault _loadFault;
    [Command]
    private void SwitchMode()
    {
        if (!CanOperate || ScriptMode) return;
        (_disconnect, _loadFault, Mode) = (_disconnect, _loadFault) switch
        {
            (false, LoadFault.None) => (true, LoadFault.None, "C 站断线仿真"),
            (true, _) when _catalogState.Active.Program.UsesLoad => (false, LoadFault.Open, "C 站负载开路"),
            (_, LoadFault.Open) => (false, LoadFault.HalfResistance, "C 站阻值减半"),
            _ => (false, LoadFault.None, "正常仿真")
        };
        ResetBatch();
    }

    private void ResetBatch()
    {
        foreach (var station in _stations) station.Reset(false);
        LastBatch = null;
        Wave = new([]);
        HasTrace = false;
        HasBatch = false;
        HasReport = false;
        Progress = "等待启动";
        if (!_catalogState.Active.Program.UsesLoad && _loadFault != LoadFault.None)
        {
            _loadFault = LoadFault.None;
            Mode = "正常仿真";
        }
        Message = _disconnect ? "下次测试将模拟 C 工位通信中断。" :
            _loadFault != LoadFault.None ? $"下次测试将模拟{Mode}。" : "四个工位已就绪。";
    }

    [Command]
    private void Start()
    {
        if (!CanOperate || !CheckRevision()) return;
        var inputs = _stations.Select(s => new StationInput(s.Id, s.Serial)).ToArray();
        ResetBatch();
        Busy = CanStop = true;
        Progress = "0 / 4";
        Message = ScriptMode ? "正在运行四工位脚本仿真…" : "正在连接本机仿真仪器并执行测试…";
        foreach (var station in _stations) station.Reset(true);
        _cancel = new();
        Pending = RunAsync(inputs, _disconnect, _cancel.Token);
    }

    private async Task RunAsync(StationInput[] inputs, bool disconnect, CancellationToken token)
    {
        int done = 0;
        void Complete(TestRunResult result) => _dispatcher.TryPost(() =>
        {
            _stations.Single(s => s.Id == result.StationId).Show(result);
            Progress = $"{++done} / 4";
        });
        BatchResult? batch = null;
        string? error = null;
        try
        {
            var script = _batchScript;
            batch = await Task.Run(() => script != null
                ? Scripts.ScriptBench.BatchAsync(_storage, script, inputs, token, Complete)
                : SimulationBatch.RunAsync(_storage, inputs, _catalogState.Active, disconnect, token, Complete, _loadFault)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { error = "本次测试已取消。"; }
        catch (Exception ex) { error = "测试未完成，需复核。 " + ex.Message; }
        _dispatcher.TryPost(() =>
        {
            foreach (var station in _stations)
            {
                station.Editable = true;
                if (station.Status == "执行中") station.Status = token.IsCancellationRequested ? "已取消" : "未完成";
            }
            LastBatch = batch;
            if (batch != null)
            {
                foreach (var result in batch.Results) _stations.Single(s => s.Id == result.StationId).Show(result);
                HasBatch = true;
                FocusBatch(batch);
                HasReport = Directory.Exists(Path.Combine(batch.Directory, "reports"));
                Message = string.Join("      ", _stations.GroupBy(s => s.Status).Select(g => $"{g.Key}  {g.Count()}"));
                Progress = "本批结束";
            }
            else
            {
                Message = error!;
                Progress = token.IsCancellationRequested ? "已取消" : "未完成";
            }
            Busy = CanStop = false;
            _cancel?.Dispose();
            _cancel = null;
        });
    }

    [Command]
    public void Stop()
    {
        if (!CanStop) return;
        CanStop = false;
        if (StudioOpen)
        {
            ScriptPaused = false;
            if (LastPause != null) RefreshDebugger();
            ScriptStatus = "等待脚本停止…";
        }
        else if (DebugOpen) { DebugStatus = "等待调试退出并清理…"; Paused = false; }
        else Message = "已请求取消，等待所有工位退出并完成清理…";
        _cancel?.Cancel();
    }

    [Command]
    private void Review()
    {
        if (LastBatch is not { } batch) return;
        if (!Wide) FocusBatch(batch);
        DetailsOpen = true;
        Fit();
    }

    private void FocusBatch(BatchResult batch)
    {
        var focus = batch.Results.FirstOrDefault(r => r.Verdict == TestVerdict.Fail)
            ?? batch.Results.FirstOrDefault(r => r.State != TestRunState.Completed || !r.EvidenceComplete)
            ?? batch.Results[0];
        Select(_stations.Single(station => station.Id == focus.StationId), initial: true);
    }
    [Command] private void ViewA() => Select(A);
    [Command] private void ViewB() => Select(B);
    [Command] private void ViewC() => Select(C);
    [Command] private void ViewD() => Select(D);
    [Command] private void Back()
    {
        DetailsOpen = false;
        if (Wide) Fit();
    }
    [Command] private void Exit() { if (!Busy) CloseRequested?.Invoke(); }

    private void Select(StationViewModel station, bool initial = false)
    {
        if (LastBatch is not { } batch) return;
        var run = batch.Results.Single(r => r.StationId == station.Id);
        DetailTitle = $"工位 {station.Id}    /    {station.Status}    /    {run.DutId}";
        HasTrace = batch.Traces.TryGetValue(station.Id, out var trace);
        if (trace != null)
        {
            Wave = Chart(trace);
            var stats = run.Steps.FirstOrDefault(step => step.Invocation.StepPath == "main/statistics");
            string selection = stats?.Inputs.GetValueOrDefault("count")?.Number == 128
                ? (stats.Inputs.GetValueOrDefault("start")?.Number == 128 ? "后 128 点" : "前 128 点") : "全段";
            DetailInfo = $"RMS    {station.Reading} V       {Limit}    统计 {selection}    采样间隔 {trace.Period * 1e6:G4} μs";
        }
        else
        {
            Wave = new([]);
            DetailInfo = $"执行状态    {run.State}      判定    {run.Verdict}      未取得波形";
        }
        if (ScriptMode) DetailInfo = $"脚本仿真    {ProgramTitle}    {run.State}    {run.Verdict}";
        var rows = ScriptMode ? Scripts.ScriptBench.Rows(run) : Metric.Rows(run);
        ItemStatus = string.Join("\n", rows.Select(r => r.Verdict == TestVerdict.Fail ? "" : r.Status));
        FailedItems = string.Join("\n", rows.TakeWhile(r => r.Verdict == TestVerdict.Fail).Select(r => r.Status));
        ItemNames = string.Join("\n", rows.Select(r => r.Label));
        ItemValues = string.Join("\n", rows.Select(r => r.Reading));
        ItemRules = string.Join("\n", rows.Select(r => r.Rule));
        ItemNote = Metric.Note(run);
        if (ScriptMode && run.State == TestRunState.Completed)
            ItemNote = $"设备等待合计    {run.Steps.Sum(s => s.Outputs.GetValueOrDefault("waitMs")?.Number ?? 0):F2} ms";
        RunTimings = string.Join("\n", run.Steps.OrderByDescending(s => s.Verdict == TestVerdict.Fail || s.State == TestStepState.Error)
            .SelectMany(s => new[] { Timing(s) }.Concat(s.Diagnostics)).Concat(run.Errors));
        bool openItems = initial ? Metric.Results(run).Any(r => r.Verdict == TestVerdict.Fail) : ShowItems;
        SetReviewPage(openItems || !HasTrace);
        if (Wide && !DetailsOpen) Fit();
    }

    [Command]
    private void Reports()
    {
        if (LastBatch is null || !HasReport) return;
        try { Process.Start(new ProcessStartInfo(Path.Combine(LastBatch.Directory, "reports")) { UseShellExecute = true }); }
        catch (Exception ex) { Message = "无法打开报告目录。 " + ex.Message; }
    }
}
