using System.Diagnostics;
using System.Collections.Concurrent;
using Ate.Scripts;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.Gui.Core;
using SimpleSharp.Gui.Mvvm;
using SimpleSharp.TestEngine;

namespace Ate.Runner;

public sealed partial class RunnerModel : ObservableObject
{
    private readonly Action<Action> _post;
    private readonly string _storage;
    public RunnerModel(IUiDispatcher dispatcher, string storage) : this(action => dispatcher.TryPost(action), storage) { }

    internal RunnerModel(Action<Action> post, string storage)
    {
        _post = post;
        _storage = storage;
        PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(SerialA) or nameof(SerialB) or nameof(SerialC) or nameof(SerialD))
            {
                if (Loaded && !Running && !Finished && Confirmed != 0) Status = "编号已变更，请重新确认。";
                ResetChecks();
            }
        };
    }

    internal RunPackage? Package => _package;
    public OperatorPlan Operation => _package?.Operation ?? OperatorPlan.Default;
    internal bool Single => Operation.Order.Length == 1;
    [Observable] private string _pcsSummary = "";
    public string? LastDirectory { get; private set; }
    public int Confirmed { get; private set; }
    internal VerdictRow[] PcsRows { get; private set; } = [];
    internal Dictionary<string, MeasurementSeries[]> Readings { get; private set; } = [];
    internal event Action<NodeEvent>? Reading;
    [Observable] private bool _monitoring;
    [Observable] private bool _viewing;
    [Observable] private bool _hasPages;
    [Observable] private string _pageLabel = "测试页面";
    internal ViewPage[] DisplayPages { get; private set; } = [];
    private string OpenPageLabel => _package?.Visual?.Display?.Pages.Length > 0 ? "测试页面" : "公开结果";
    internal OutputFrame? CompletedOutputs { get; private set; }
    internal string OutputError { get; private set; } = "";
    [Observable] private string _monitorLabel = "数值监视";
    public event Action? LayoutChanged;
    public event Action? EditingDone;
    [Observable] private bool _needsCheck;
    [Observable] private bool _receiptPending;
    [Observable] private string _prompt = "";
    [Observable] private string _startText = OperatorPlan.Default.StartLabel;
    [Observable] private string _caption = OperatorPlan.Default.Caption;
    [Observable] private string _workflow = "";
    [Observable] private string _serialHint = "产品序列号";

    private RunPackage? _package;
    private CancellationTokenSource? _stop;
    private string? _reports;
    public Func<string?>? SelectPackage { get; set; }
    public Task Pending { get; private set; } = Task.CompletedTask;
    [Observable] private bool _running;
    [Observable] private bool _loaded;
    [Observable] private bool _canReport;
    [Observable] private bool _finished;
    [Observable] private string _title = "尚未装载运行包";
    [Observable] private string _info = "请选择由 ATE.NET Studio 导出的 .atepkg 文件。";
    [Observable] private string _serialA = "";
    [Observable] private string _serialB = "";
    [Observable] private string _serialC = "";
    [Observable] private string _serialD = "";
    [Observable] private string _summaryA = "";
    [Observable] private string _summaryB = "";
    [Observable] private string _summaryC = "";
    [Observable] private string _summaryD = "";
    [Observable] private string _stateA = "等待";
    [Observable] private string _stateB = "等待";
    [Observable] private string _stateC = "等待";
    [Observable] private string _stateD = "等待";
    [Observable] private string _status = "仅装载可信的本地运行包。";
    [Observable] private string _details = "";

    [Command] private void Browse()
    {
        if (Running || ReceiptPending) return;
        try { if (SelectPackage?.Invoke() is { } path) Load(path); }
        catch (Exception e) { Status = e.Message; }
    }

    public void Load(string path)
    {
        if (Running || ReceiptPending) return;
        EditingDone?.Invoke();
        ClearMonitor();
        PcsRows = [];
        Loaded = CanReport = Finished = false;
        SerialA = SerialB = SerialC = SerialD = "";
        _package = null;
        LastDirectory = _reports = null;
        Title = "尚未装载运行包";
        Info = Details = "";
        PcsSummary = "";
        StateA = StateB = StateC = StateD = "等待";
        SummaryA = SummaryB = SummaryC = SummaryD = "";
        try
        {
            _package = RunPackage.Open(path);
            var release = _package;
            Title = $"{release.Name}    /    v{release.Version}";
            Info = $"{Path.GetFileName(path)}    ·    SHA-256  {release.Digest[..16]}…";
            Details = release.Visual is { } visual
                ? $"{(visual.InspectionPlan() == null ? "可视化仿真" : "记录复算")}   {visual.Model}   /   {visual.Blocks.Length} 个节点\n" + string.Join("\n", visual.Blocks.Select(b => b.Title))
                : release.Release.Source.DevicePlan()?.Tree() ?? "三文件脚本工程";
            DisplayPages = release.Visual switch
            {
                { Display.Pages.Length:>0 } configured => configured.Display.Pages,
                { Schema:2 } unconfigured => OutputCatalog.RawPages(OutputCatalog.For(unconfigured)),
                _ => []
            };
            Loaded = true;
            if (release.Visual?.InspectionPlan() is { } pcs)
            {
                var sources = pcs.Cases.Where(c => c.Capture != null).GroupBy(c => c.Capture!.Source)
                    .Select(g => $"{g.Key} {g.Count()} 组");
                PcsSummary = string.Join("\n", new[]
                {
                    $"{pcs.Category}  ·  {pcs.Mode}  ·  {pcs.RatedKW:G6} kW",
                    $"工况 {pcs.Cases.Length} 组    检查记录 {pcs.Evidence.Length} 条",
                    string.Join("   ", sources), "仅复算已保存记录，不控制现场设备。"
                });
                Status = pcs.Session.Serial.Length == 0 ? "请核对单台 PCS 序列号和记录来源。" : "请录入与试验记录一致的 PCS 序列号。";
            }
            else Status = "请确认工程版本，输入四个不同的序列号。";
        }
        catch (Exception error)
        {
            Loaded = false;
            _package = null;
            DisplayPages = [];
            Status = "装载失败    " + error.Message;
        }
        HasPages = DisplayPages.Length > 0;
        PageLabel = OpenPageLabel;
        Caption = Operation.Caption;
        StartText = Operation.StartLabel;
        SerialHint = Operation.Prefix == "" ? "产品序列号" : "编号前缀    " + Operation.Prefix;
        Workflow = Single ? (Operation.Review ? "结果签收" : "单工位") : Loaded ? $"{Operation.Order}    /    {(Operation.Unique ? "跨批排重" : "同批排重")}" +
            (Operation.Review ? "    /    结果签收" : "") : "";
        ResetChecks();
        LayoutChanged?.Invoke();
    }

    private StationInput[] Inputs() => Single ? [new("A", SerialA)] :
        [new("A", SerialA), new("B", SerialB), new("C", SerialC), new("D", SerialD)];

    private void ResetChecks()
    {
        Confirmed = 0;
        UpdatePrompt();
    }

    private void UpdatePrompt()
    {
        NeedsCheck = Loaded && Confirmed < Operation.Checks.Length;
        Prompt = NeedsCheck ? $"{Confirmed + 1} / {Operation.Checks.Length}    {Operation.Checks[Confirmed]}" : "";
    }

    [Command] public void ConfirmStep()
    {
        if (!NeedsCheck || Running || Finished) return;
        EditingDone?.Invoke();
        try { _package!.ValidateInputs(Inputs()); }
        catch (ArgumentException e) { Status = e.Message; return; }
        Confirmed++;
        UpdatePrompt();
        Status = NeedsCheck ? "请继续核对准备步骤。" : "准备完成，核对编号后再启动。";
    }

    [Command] public void AcceptResults()
    {
        if (!ReceiptPending || Running || !Finished) return;
        if (LastDirectory is { } directory)
        {
            try
            {
                var data = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
                {
                    Reviewed = DateTimeOffset.UtcNow, Package = _package!.Digest, Stations = Inputs()
                });
                string destination = Path.Combine(directory, "review.json");
                string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                    {
                        file.Write(data);
                        file.Flush(true);
                    }
                    File.Move(temporary, destination);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            catch (Exception e) { Status = "签收记录未保存，请检查目录。 " + e.Message; return; }
        }
        ReceiptPending = false;
        Status = "已复核，可换件或装载其他运行包。";
    }

    [Command] public void NextBatch()
    {
        if (!Loaded || Running || !Finished || ReceiptPending) return;
        ClearMonitor();
        SerialA = SerialB = SerialC = SerialD = "";
        StateA = StateB = StateC = StateD = "等待";
        SummaryA = SummaryB = SummaryC = SummaryD = "";
        PcsRows = [];
        Finished = CanReport = false;
        LastDirectory = _reports = null;
        Status = Single ? "请重新核对设备序列号与记录。" : "请录入下一批四个不同的序列号。";
        Details = "";
        ResetChecks();
    }

    private void ClearMonitor()
    {
        Monitoring = false;
        MonitorLabel = "数值监视";
        Readings = [];
        Viewing = false;
        PageLabel = OpenPageLabel;
        CompletedOutputs = null;
        OutputError = "";
    }

    [Command] private void TogglePages()
    {
        if (!HasPages || !Running && !Finished) return;
        Monitoring = false;
        MonitorLabel = "数值监视";
        Viewing = !Viewing;
        PageLabel = Viewing ? "返回操作台" : OpenPageLabel;
    }

    [Command] private void ToggleMonitor()
    {
        if (!Running && !Finished) return;
        Viewing = false;
        PageLabel = OpenPageLabel;
        Monitoring = !Monitoring;
        MonitorLabel = Monitoring ? "返回操作台" : "数值监视";
    }

    [Command] public void Start()
    {
        if (_package is not { } package || Running || Finished) return;
        EditingDone?.Invoke();
        var inputs = Inputs();
        try { package.ValidateInputs(inputs); }
        catch (ArgumentException e) { Status = e.Message; return; }
        if (NeedsCheck) { Status = "请先按顺序核对准备步骤。"; return; }
        var confirmed = Operation.Checks.Take(Confirmed).ToArray();
        ClearMonitor();
        bool monitor = Reading != null;
        bool composed = monitor && HasPages;
        Running = true;
        CanReport = false;
        StateA = StateB = StateC = StateD = "运行中";
        SummaryA = SummaryB = SummaryC = SummaryD = Single ? "复算记录…" : "执行仿真序列…";
        Status = Single ? "正在复算 PCS 记录…" : "正在执行四工位仿真…";
        Details = "";
        _stop = new();
        var token = _stop.Token;
        Pending = Task.Run(async () =>
        {
            Task<BatchResult>? execution = null;
            try
            {
                execution = package.RunAsync(_storage, inputs, token, result => _post(() => Display(result)), confirmed,
                    monitor ? QueueReadings() : null);
                var batch = await execution;
                var measurements = new Dictionary<string, MeasurementSeries[]>();
                var pages = new List<VisualOutputs>();
                string outputError = "";
                if (monitor)
                    foreach (var r in batch.Results)
                    {
                        Trace[] waves = [];
                        if (composed || r.Steps.Any(s => s.Outputs.ContainsKey("wave")))
                        {
                            try
                            {
                                var record = await new RunArchive(_storage).ReadAsync(new(batch.Id, r.StationRunId));
                                if (record.IntegrityVerified) waves = record.Traces;
                                if (composed) pages.Add(VisualOutputs.Read(record));
                            }
                            catch (Exception e) when (composed && e is not OutOfMemoryException)
                            {
                                outputError += $"{r.StationId} 归档无法回放，请复核过程记录。 ";
                            }
                        }
                        measurements[r.StationId] = MeasurementBook.Read(r, package.Visual, waves);
                    }
                var frame = composed ? VisualOutputs.Frame(pages) : null;
                var text = string.Join("\n\n", batch.Results.Select(r => string.Join("\n", ScriptBench.Describe(r))));
                var summary = package.Visual is { } source && source.InspectionPlan() != null &&
                    batch.Results.Single() is { State: TestRunState.Completed, EvidenceComplete: true } result
                    ? PcsReport.RunSummary(source,result) : null;
                _post(() =>
                {
                    LastDirectory = batch.Directory;
                    Readings = measurements;
                    CompletedOutputs = frame;
                    OutputError = outputError;
                    _reports = Path.Combine(batch.Directory, "reports");
                    CanReport = Directory.Exists(_reports);
                    Details = text;
                    if (Single && batch.Results.Single().State == TestRunState.Completed)
                        PcsRows = ScriptBench.Rows(batch.Results.Single()).OrderBy(r => r.Verdict switch
                        {
                            TestVerdict.Fail => 0, TestVerdict.Indeterminate => 1, TestVerdict.Pass => 2, _ => 3
                        }).ToArray();
                    bool review = batch.Results.Any(r => r.State != TestRunState.Completed || !r.EvidenceComplete ||
                        r.Verdict is not (TestVerdict.Pass or TestVerdict.Fail));
                    Status = batch.Results.Any(r => r.State == TestRunState.Cancelled) ? "取消完成，请复核已记录的结果。" :
                        summary != null ? summary : review ? "存在未判定、异常或未完成的记录，请复核。" :
                        $"测试结束    合格 {batch.Results.Count(r => r.Verdict == TestVerdict.Pass)}    超限 {batch.Results.Count(r => r.Verdict == TestVerdict.Fail)}";
                    Finished = true;
                    ReceiptPending = package.Operation.Review;
                });
            }
            catch (Exception e)
            {
                _post(() =>
                {
                    SummaryA = SummaryB = SummaryC = SummaryD = "";
                    if (execution == null && !token.IsCancellationRequested)
                    {
                        StateA = StateB = StateC = StateD = "未接纳";
                        ClearMonitor();
                        Status = "未启动    " + e.Message;
                        ResetChecks();
                        return;
                    }
                    Finished = true;
                    ReceiptPending = package.Operation.Review;
                    Status = token.IsCancellationRequested ? "取消完成" : "执行异常    " + e.Message;
                    if (StateA == "运行中") StateA = "未完成";
                    if (StateB == "运行中") StateB = "未完成";
                    if (StateC == "运行中") StateC = "未完成";
                    if (StateD == "运行中") StateD = "未完成";
                });
            }
            finally { _post(() => { Running = false; _stop?.Dispose(); _stop = null; }); }
        });
    }

    // At most one UI message per burst, even when four stations finish steps concurrently.
    private Action<NodeEvent> QueueReadings()
    {
        var queue = new ConcurrentQueue<NodeEvent>();
        int posted = 0;
        return e =>
        {
            queue.Enqueue(e);
            if (Interlocked.Exchange(ref posted, 1) != 0) return;
            _post(() =>
            {
                Interlocked.Exchange(ref posted, 0);
                while (queue.TryDequeue(out var value)) Reading?.Invoke(value);
            });
        };
    }

    private void Display(TestRunResult r)
    {
        string state = r.State == TestRunState.Cancelled ? "已取消" : r.State != TestRunState.Completed ? "异常" : !r.EvidenceComplete ? "待复核" :
            r.Verdict switch { TestVerdict.Pass => "合格", TestVerdict.Fail => "超限", _ => "待复核" };
        state += $"   {r.Steps.Count} 步";
        var clauses = Components.ClauseSummary.Read(r);
        var main = ScriptBench.Rows(r).FirstOrDefault();
        var summary = r.State != TestRunState.Completed ? "请查看运行明细" : main == null ? "" : $"{main.Label}    {main.Reading}";
        if (clauses.Length > 0 && r.State == TestRunState.Completed) summary = Components.ClauseSummary.Summary(clauses);
        switch (r.StationId)
        {
            case "A": StateA = state; SummaryA = summary; break;
            case "B": StateB = state; SummaryB = summary; break;
            case "C": StateC = state; SummaryC = summary; break;
            case "D": StateD = state; SummaryD = summary; break;
        }
    }

    [Command] public void Stop()
    {
        if (_stop == null) return;
        Status = "正在取消，等待工位退出…";
        _stop.Cancel();
    }

    [Command] private void Reports()
    {
        if (!CanReport || _reports == null) return;
        try { Process.Start(new ProcessStartInfo(_reports) { UseShellExecute = true }); }
        catch (Exception e) { Status = e.Message; }
    }
}
