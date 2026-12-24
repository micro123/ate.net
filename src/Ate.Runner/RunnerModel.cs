using Ate.Desktop;
using Ate.Outputs;
using Ate.Scripts;
using Ate.Visual;
using SimpleSharp.Gui.Core;
using SimpleSharp.Gui.Mvvm;

namespace Ate.Runner;

public sealed partial class RunnerModel : ObservableObject
{
    internal RunnerBench Bench { get; }
    public RunnerModel(IUiDispatcher dispatcher, string storage)
        : this(new RunnerBench(action => dispatcher.TryPost(action), storage)) { }

    internal RunnerModel(RunnerBench bench)
    {
        Bench = bench;
        Bench.Changed += Refresh;
        Bench.JobChanged += Changed;
        Bench.InterlockChanged += Interlock;
        if (bench.Package != null || bench.Profile != null || bench.LoadFailed || bench.Blocked) Refresh();
    }

    private void Interlock()
    {
        CanChange = Bench.CanChange;
        LocalAllowed = Bench.LocalAllowed;
        CanPrepare = Bench.CanStart;
        foreach (var job in Bench.Jobs) JobChanged?.Invoke(job);
    }

    [Observable] private bool _localAllowed = true;
    [Observable] private bool _canPrepare;
    internal RunPackage? Package => Bench.Package;
    public OperatorPlan Operation => Bench.Operation;
    internal bool Single => Package?.Visual?.HasInspectionPlan == true && Operation.Order.Length == 1;
    internal bool Independent => Bench.Independent;
    internal string[] ScanOrder => Bench.ScanOrder;
    internal string[] Ids => Bench.Ids;
    internal RunnerStation this[string id] => Bench[id];
    internal RunnerJob? Active => _active;
    private RunnerJob? _active;
    internal string? Selected { get; private set; }
    private readonly Dictionary<RunnerJob, InstrumentTarget> _targets = [];
    internal InstrumentTarget? Target => _active == null ? null : _targets.GetValueOrDefault(_active);
    internal string SourceLabel => Single ? "仅复算" : Target?.Label ??
        (_active is { Finished:true, Physical:true } ? "实测记录" : "仅仿真");
    internal string TargetStation => Independent ? Selected! : ScanOrder[0];
    internal bool CanBind => CanChange && Package?.Visual is { HasInspectionPlan:false } &&
        _active is { Running:false, Finished:false, Confirmed:0 };

    internal void SetTarget(InstrumentTarget? target)
    {
        if (!CanBind) return;
        var job = _active!;
        if (target != null)
        {
            target.Validate(Package!.Visual!, TargetStation);
            if (target.Live && job.Stations.Length != 1)
                throw new InvalidDataException("本机仪器需要单工位或独立工位。");
            _targets[job] = target;
        }
        else _targets.Remove(job);
        job.Status = "已应用" + SourceLabel + "，请核对设备后手动启动。";
        Bench.Notify(job);
    }
    internal bool AnyRunning => Bench.AnyRunning;
    internal bool AnyReceipt => Bench.AnyReceipt;
    internal StationProfile? Profile => Bench.Profile;
    public string? LastDirectory => _active?.LastDirectory;
    public int Confirmed => _active?.Confirmed ?? 0;
    public Task Pending => Bench.Pending;
    internal VerdictRow[] PcsRows => _active?.PcsRows ?? [];
    internal Dictionary<string, MeasurementSeries[]> Readings => _active?.Readings ?? [];
    internal OutputFrame? CompletedOutputs => _active?.CompletedOutputs;
    internal string OutputError => _active?.OutputError ?? "";
    internal event Action<NodeEvent>? Reading { add => Bench.Reading += value; remove => Bench.Reading -= value; }
    internal event Action<RunnerJob>? JobChanged;
    internal event Action<RunnerJob>? Starting;
    internal event Action<RunnerJob>? Cleared;
    public Func<string?>? SelectPackage { get; set; }
    public Func<bool, string?>? ChooseStations { get; set; }
    [Observable] private string _pcsSummary = "";
    [Observable] private bool _canChange = true;
    [Observable] private string _detailHeading = "流程与测量明细";
    [Observable] private string _nextText = "下一批";
    [Observable] private string _stopText = "取消运行";
    [Observable] private bool _monitoring;
    [Observable] private bool _viewing;
    [Observable] private bool _hasPages;
    [Observable] private string _pageLabel = "测试页面";
    internal ViewPage[] DisplayPages { get; private set; } = [];
    private string OpenPageLabel => Package?.Visual?.Display?.Pages.Length > 0 ? "测试页面" : "公开结果";
    [Observable] private string _monitorLabel = "数值监视";
    public event Action? LayoutChanged;
    public event Action? EditingDone;
    [Observable] private bool _needsCheck;
    [Observable] private bool _receiptPending;
    [Observable] private string _prompt = "";
    [Observable] private string _startText = OperatorPlan.Default.StartLabel;
    private string StandbyCaption => Profile == null ? "测试操作台" : $"测试操作台    ·    {Profile.Stations.Length} 工位";
    [Observable] private string _caption = "测试操作台";
    [Observable] private string _workflow = "";
    [Observable] private string _serialHint = "产品序列号";

    [Observable] private bool _running;
    [Observable] private bool _loaded;
    [Observable] private bool _canReport;
    [Observable] private bool _finished;
    [Observable] private string _title = "尚未装载运行包";
    [Observable] private string _info = "请选择由 ATE.NET Studio 导出的 .atepkg 文件。";
    [Observable] private string _status = "仅装载可信的本地运行包。";
    [Observable] private string _details = "";

    internal Action<Action>? ConfirmReplacement { get; set; }
    [Observable] private bool _preparing;

    [Command] private void Browse()
    {
        if (!CanChange) return;
        try
        {
            void Open() { if (CanChange && SelectPackage?.Invoke() is { } path) Load(path); }
            if (ConfirmReplacement == null) Open(); else ConfirmReplacement(Open);
        }
        catch (Exception e) { Status = e.Message; }
    }

    public void Load(string path)
    {
        if (CanChange) Bench.Load(path);
    }

    public void Configure(StationProfile? profile) => Bench.Configure(profile);

    private string _overview = "";
    internal string Overview => _overview;
    private void Refresh()
    {
        _targets.Clear();
        EditingDone?.Invoke();
        ClearMonitor();
        CanChange = Bench.CanChange;
        Status = Bench.Blocked ? "存在中断或证据冲突，请在本机复核。" : Bench.Status;
        PcsSummary = "";
        if (Package is not { } release)
        {
            Loaded = HasPages = false;
            _overview = Workflow = Info = Details = "";
            SerialHint = "产品序列号";
            Title = "尚未装载运行包";
            Caption = StandbyCaption;
            DisplayPages = [];
            _active = null;
            Selected = null;
            Publish();
            LayoutChanged?.Invoke();
            return;
        }
        Title = $"{release.Name}    /    v{release.Version}";
        Info = $"{Path.GetFileName(Bench.LocalFile) ?? "已启用版本"}    ·    整包  {release.PackageId[..12]}…";
        string details = release.Visual is { } visual
            ? $"{(visual.InspectionPlan() == null ? "可视化流程" : "记录复算")}   {visual.Model}   /   {visual.Blocks.Length} 个节点\n" + string.Join("\n", visual.Blocks.Select(b => b.Title))
            : (release.Release.Source.CSharp ? "C# / DC/1    仅限可信仿真程序集\n" : "") +
                (release.Release.Source.DevicePlan()?.Tree() ?? "三文件脚本工程");
        DisplayPages = release.Visual switch
        {
            { Display.Pages.Length:>0 } configured => configured.Display.Pages,
            { Schema:2 } unconfigured => OutputCatalog.RawPages(OutputCatalog.For(unconfigured)),
            _ => []
        };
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
        }
        _overview = details;
        var plan = release.Stations;
        foreach (var job in Bench.Jobs)
            if (!job.Finished) job.Details = details;
        Selected = Bench.Recovering
            ? plan.ScanOrder.FirstOrDefault(id => Bench[id].Job.ReceiptPending) ??
                plan.ScanOrder.FirstOrDefault(id => Bench[id].Job.Finished) ?? plan.ScanOrder[0]
            : plan.ScanOrder[0];
        _active = Bench[Selected].Job;
        Loaded = true;
        HasPages = DisplayPages.Length > 0;
        PageLabel = OpenPageLabel;
        Caption = Operation.Caption == OperatorPlan.Default.Caption && plan.Digest != null
            ? $"{plan.Ids.Length} 工位测试" : Operation.Caption;
        SerialHint = Operation.Prefix == "" ? "产品序列号" : "编号前缀    " + Operation.Prefix;
        var mode = Single ? "单工位" : (Independent ? "独立" : "整批") + $" · {plan.Ids.Length} 工位 · 并发 {plan.MaxParallel}";
        Workflow = mode + (Operation.Unique ? " · 跨批排重" : "") + (Operation.Review ? " · 签收" : "");
        NextText = Independent ? "本站换件" : "下一批";
        Publish();
        LayoutChanged?.Invoke();
    }

    internal bool Select(string id)
    {
        if (!Ids.Contains(id)) return false;
        var station = Bench[id];
        if (Selected == id) return true;
        Selected = id;
        if (_active == station.Job)
        {
            JobChanged?.Invoke(_active);
            return true;
        }
        ClearMonitor();
        _active = station.Job;
        Publish();
        JobChanged?.Invoke(_active);
        return true;
    }

    private void Changed(RunnerJob job)
    {
        CanChange = Bench.CanChange;
        if (_active == job) Publish();
        JobChanged?.Invoke(job);
    }

    private void Publish()
    {
        var job = _active;
        CanPrepare = Bench.CanStart;
        Preparing = job is { Preparing:true, Running:false, Finished:false };
        StopText = Preparing ? "放弃准备" : Independent ? "取消本站" : "取消运行";
        NeedsCheck = job?.NeedsCheck == true;
        ReceiptPending = job?.ReceiptPending == true;
        Prompt = job?.Prompt ?? "";
        CanReport = job?.CanReport == true;
        Details = job?.Details ?? "";
        if(Package?.Resources is { Length:>0 } resources)
            Details="设备监视    资源 / 状态 / 使用者 / 等待 / 最近事件\n"+
                string.Join("\n",resources.Select(r=>$"{r.Resource}   {r.State}   {string.Join(',',r.Users)}   {string.Join(',',r.Waiting)}   {r.LastEvent}"))+"\n\n"+Details;
        StartText = Independent ? $"启动 {Selected}" : !Single && Operation.StartLabel == OperatorPlan.Default.StartLabel && Package?.Stations.Digest != null
            ? $"启动整批 · {Ids.Length} 件" : Operation.StartLabel;
        if (Target is { } target)
            StartText = (target.Live ? "启动实测" : "启动仿真") + (Independent ? " " + Selected : "") +
                (target.Selection.Partial ? " " + target.Selection.Coverage : "");
        if (job != null) Status = (Independent ? $"工位 {Selected}    " : "") +
            (Bench.Recovering && !job.Finished ? "请选择尚未交接的工位，完成复核与换件。" : job.Status);
        Finished = job?.Finished == true;
        Running = job?.Running == true;
        if (!Running && !Finished) ClearMonitor();
    }

    private void Apply(Action<RunnerJob> operation)
    {
        if (_active == null || !LocalAllowed) return;
        EditingDone?.Invoke();
        var job = _active;
        try { operation(job); }
        catch (Exception e) { job.Status = e.Message; }
        if (Bench.Jobs.Contains(job)) Bench.Notify(job);
    }

    [Command] public void ConfirmStep() => Apply(job => job.ConfirmStep());
    [Command] public void AcceptResults() => Apply(job => job.AcceptResults());
    [Command] public void NextBatch() => Apply(job =>
    {
        if (!job.Finished || job.Running || job.ReceiptPending) return;
        ClearMonitor();
        if (!Independent) Selected = ScanOrder[0];
        Bench.Next(job);
        job.Details = _overview;
        Cleared?.Invoke(job);
    });

    [Command] public void Start() => Apply(job =>
    {
        if (job.Running || job.Finished || Bench.Configuring) return;
        var target = Target;
        target?.Validate(Package!.Visual!, TargetStation);
        if (target?.Live == true && Bench.Jobs.Any(other => other.Running && other.Physical))
            throw new InvalidOperationException("另一工位正在使用本机仪器，请等待其结束。");
        Bench.Start(job, HasPages, target?.Selection);
        if (job.Running) Starting?.Invoke(job);
    });

    [Command] private void CancelAction()
    {
        if (Preparing) Discard(); else Stop();
    }

    public void Discard() => Apply(job => job.Discard());
    [Command] public void Stop() => _active?.Stop();
    [Command] private void Reports() => Apply(job =>
    {
        if (!job.CanReport || job.LastDirectory == null) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                Path.Combine(job.LastDirectory, "reports")) { UseShellExecute = true });
        }
        catch (Exception e) { job.Status = e.Message; }
    });

    public void StopAll() => Bench.StopAll();

    private void ClearMonitor()
    {
        Monitoring = Viewing = false;
        MonitorLabel = "数值监视";
        PageLabel = OpenPageLabel;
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
}
