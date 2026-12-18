using Ate.Outputs;
using Ate.Scripts;
using Ate.Visual;
using SimpleSharp.Gui.Core;
using SimpleSharp.Gui.Mvvm;

namespace Ate.Runner;

public sealed partial class RunnerModel : ObservableObject
{
    private readonly Action<Action> _post;
    private readonly string _storage;
    private RunPackage? _package;
    private StationProfile? _profile;
    private RunnerJob[] _jobs = [];
    private Dictionary<string, RunnerStation> _stations = [];
    private RunnerJob? _active;

    public RunnerModel(IUiDispatcher dispatcher, string storage) : this(action => dispatcher.TryPost(action), storage) { }

    internal RunnerModel(Action<Action> post, string storage)
    {
        _post = post;
        _storage = storage;
    }

    internal RunPackage? Package => _package;
    public OperatorPlan Operation => _package?.Operation ?? OperatorPlan.Default;
    internal bool Single => _package?.Visual?.HasInspectionPlan == true && Operation.Order.Length == 1;
    internal bool Independent => _package?.Stations.Independent == true;
    internal string[] ScanOrder => _package?.Stations.ScanOrder.ToArray() ?? [];
    internal string[] Ids => _package?.Stations.Ids.ToArray() ?? [];
    internal RunnerStation this[string id] => _stations[id];
    internal RunnerJob? Active => _active;
    internal string? Selected { get; private set; }
    internal bool AnyRunning => _jobs.Any(j => j.Running);
    internal bool AnyReceipt => _jobs.Any(j => j.ReceiptPending);
    internal StationProfile? Profile => _profile;
    public string? LastDirectory => _active?.LastDirectory;
    public int Confirmed => _active?.Confirmed ?? 0;
    public Task Pending => Task.WhenAll(_jobs.Select(j => j.Pending));
    internal VerdictRow[] PcsRows => _active?.PcsRows ?? [];
    internal Dictionary<string, MeasurementSeries[]> Readings => _active?.Readings ?? [];
    internal OutputFrame? CompletedOutputs => _active?.CompletedOutputs;
    internal string OutputError => _active?.OutputError ?? "";
    internal event Action<NodeEvent>? Reading;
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
    private string OpenPageLabel => _package?.Visual?.Display?.Pages.Length > 0 ? "测试页面" : "公开结果";
    [Observable] private string _monitorLabel = "数值监视";
    public event Action? LayoutChanged;
    public event Action? EditingDone;
    [Observable] private bool _needsCheck;
    [Observable] private bool _receiptPending;
    [Observable] private string _prompt = "";
    [Observable] private string _startText = OperatorPlan.Default.StartLabel;
    private string StandbyCaption => _profile == null ? "测试操作台" : $"测试操作台    ·    {_profile.Stations.Length} 工位";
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

    [Command] private void Browse()
    {
        if (!CanChange) return;
        try { if (SelectPackage?.Invoke() is { } path) Load(path); }
        catch (Exception e) { Status = e.Message; }
    }

    public void Load(string path)
    {
        if (!CanChange) return;
        EditingDone?.Invoke();
        ClearMonitor();
        Loaded = HasPages = false;
        Workflow = "";
        SerialHint = "产品序列号";
        PageLabel = "测试页面";
        _active = null;
        Selected = null;
        _package = null;
        _jobs = [];
        _stations.Clear();
        _overview = "";
        PcsSummary = Info = Details = "";
        Title = "尚未装载运行包";
        DisplayPages = [];
        try
        {
            var release = RunPackage.Open(path);
            if (_profile != null) release = release.WithStations(_profile);
            Title = $"{release.Name}    /    v{release.Version}";
            Info = $"{Path.GetFileName(path)}    ·    SHA-256  {release.Digest[..12]}…";
            string details = release.Visual is { } visual
                ? $"{(visual.InspectionPlan() == null ? "可视化仿真" : "记录复算")}   {visual.Model}   /   {visual.Blocks.Length} 个节点\n" + string.Join("\n", visual.Blocks.Select(b => b.Title))
                : release.Release.Source.DevicePlan()?.Tree() ?? "三文件脚本工程";
            DisplayPages = release.Visual switch
            {
                { Display.Pages.Length:>0 } configured => configured.Display.Pages,
                { Schema:2 } unconfigured => OutputCatalog.RawPages(OutputCatalog.For(unconfigured)),
                _ => []
            };
            Status = Ready(release);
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
            Install(release, details);
        }
        catch (Exception error)
        {
            DisplayPages = [];
            Status = "装载失败    " + error.Message;
            Caption = StandbyCaption;
            Publish();
            LayoutChanged?.Invoke();
        }
    }

    public void Configure(StationProfile? profile)
    {
        if (!CanChange) throw new InvalidOperationException("请先结束全部任务并完成签收。");
        if (_package == null)
        {
            _profile = profile == null ? null : StationProfile.Decode(profile.Encode());
            Caption = StandbyCaption;
            Status = profile == null ? "使用运行包默认工位，请打开运行包。" :
                $"已选择 {profile.Stations.Length} 个工位。打开运行包后校验仪器分配。";
            return;
        }
        var bound = _package.WithStations(profile);
        _profile = bound.Stations.Profile;
        ClearMonitor();
        Status = Ready(bound);
        Install(bound, _overview);
    }

    private string _overview = "";
    private static string Ready(RunPackage package) => package.Stations.Independent
        ? "独立运行，选择工位并扫码。可分别启动、取消和换件。"
        : $"请确认工程版本，录入 {package.Stations.Ids.Length} 件产品的序列号。";

    private void Install(RunPackage release, string details)
    {
        _package = release;
        _overview = details;
        var plan = release.Stations;
        RunnerJob Create(IEnumerable<string> ids) => new(release, ids, _storage, _post, Changed, ValidateInputs)
            { Details = details, Status = Status };
        _jobs = Independent ? plan.Ids.Select(id => Create([id])).ToArray() : [Create(plan.Ids)];
        _stations = _jobs.SelectMany(job => job.Stations).ToDictionary(s => s.Id);
        Selected = plan.ScanOrder[0];
        _active = _stations[Selected].Job;
        Loaded = true;
        HasPages = DisplayPages.Length > 0;
        PageLabel = OpenPageLabel;
        Caption = Operation.Caption == OperatorPlan.Default.Caption && plan.Digest != null
            ? $"{plan.Ids.Length} 工位仿真" : Operation.Caption;
        SerialHint = Operation.Prefix == "" ? "产品序列号" : "编号前缀    " + Operation.Prefix;
        var mode = Single ? "单工位" : (Independent ? "独立" : "整批") + $" · {plan.Ids.Length} 工位 · 并发 {plan.MaxParallel}";
        Workflow = mode + (Operation.Unique ? " · 跨批排重" : "") + (Operation.Review ? " · 签收" : "");
        StopText = Independent ? "取消本站" : "取消运行";
        NextText = Independent ? "本站换件" : "下一批";
        Publish();
        LayoutChanged?.Invoke();
    }

    internal bool Select(string id)
    {
        if (!_stations.TryGetValue(id, out var station)) return false;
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
        CanChange = !AnyRunning && !AnyReceipt;
        if (_active == job) Publish();
        JobChanged?.Invoke(job);
    }

    private void Publish()
    {
        var job = _active;
        NeedsCheck = job?.NeedsCheck == true;
        ReceiptPending = job?.ReceiptPending == true;
        Prompt = job?.Prompt ?? "";
        CanReport = job?.CanReport == true;
        Details = job?.Details ?? "";
        DetailHeading = Independent ? $"工位 {Selected}  ·  测量明细" : "流程与测量明细";
        StartText = Independent ? $"启动 {Selected}" : !Single && Operation.StartLabel == OperatorPlan.Default.StartLabel && _package?.Stations.Digest != null
            ? $"启动整批 · {_stations.Count} 件" : Operation.StartLabel;
        if (job != null) Status = (Independent ? $"工位 {Selected}    " : "") + job.Status;
        Finished = job?.Finished == true;
        Running = job?.Running == true;
        if (!Running && !Finished) ClearMonitor();
    }

    private void Apply(Action<RunnerJob> operation)
    {
        if (_active == null) return;
        EditingDone?.Invoke();
        operation(_active);
        Changed(_active);
    }

    internal void ValidateInputs(StationInput[] inputs)
    {
        _package!.ValidateInputs(inputs);
        if (Independent && _stations.Values.Any(s => s.Id != inputs[0].Id &&
            string.Equals(s.Serial, inputs[0].Serial, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("该编号已在其他工位，请核对产品。");
    }

    [Command] public void ConfirmStep() => Apply(job => job.ConfirmStep());
    [Command] public void AcceptResults() => Apply(job => job.AcceptResults());
    [Command] public void NextBatch() => Apply(job =>
    {
        if (!job.Finished || job.Running || job.ReceiptPending) return;
        ClearMonitor();
        if (!Independent) Selected = ScanOrder[0];
        job.NextBatch();
        job.Details = _overview;
        Cleared?.Invoke(job);
    });

    [Command] public void Start() => Apply(job =>
    {
        if (job.Running || job.Finished) return;
        job.Start(Reading, Reading != null && HasPages);
        if (job.Running) Starting?.Invoke(job);
    });

    [Command] public void Stop() => Apply(job => job.Stop());
    [Command] private void Reports() => Apply(job => job.Reports());

    public void StopAll()
    {
        foreach (var job in _jobs) job.Stop();
    }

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
