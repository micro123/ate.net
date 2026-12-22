using System.IO.Pipes;
using System.Text.Json;
using Ate.Components;
using Ate.DataFiles;
using Ate.Devices;
using Ate.Visual;
using Ate.Workflows;

namespace Ate.Collaboration;

internal sealed partial class StudioShare : IDisposable
{
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stop = new(TimeSpan.FromMinutes(15));
    private readonly NamedPipeServerStream _pipe;
    private readonly bool _propose, _simulate, _raw, _flow, _evidence, _resources;
    private sealed record Trial(string Station,string? Proposal,TrialEvidence? Details = null);
    private readonly Dictionary<string,Trial> _trials = [];
    private readonly DataAnalysis? _data;
    private readonly DataAnalysis? _baseline;
    private readonly bool _eventsOnly;
    private readonly bool _imageOnly;
    private string? _plot;
    private readonly double _from, _to;
    private readonly string _audit;
    private readonly string _version = Guid.NewGuid().ToString("N");
    private readonly Action _changed;
    private readonly Dictionary<string,(string Request,string State)> _operations = [];
    private CancellationTokenSource? _running;
    private bool _approved, _connected, _auditFailed;
    private string? _proposal, _job;
    private VisualProject? _candidate, _trial;
    internal bool CandidateRun => _trial != null && !ReferenceEquals(_trial,Snapshot);
    internal Guid Instance { get; } = Guid.NewGuid();
    internal StudioHttp? Http { get; private set; }
    internal VisualProject? Snapshot { get; }
    internal string Description { get; private set; } = "";
    internal string? Station { get; private set; }
    internal bool Connected { get { lock (_gate) return _connected && !_stop.IsCancellationRequested; } }
    internal bool Approved { get { lock (_gate) return _approved && Connected; } }
    internal bool Closed => _stop.IsCancellationRequested;
    internal Task Completion { get; }
    internal Task Worker { get; private set; } = Task.CompletedTask;
    internal string? JobState { get { lock (_gate) return _job == null ? null : _operations[_job].State; } }
    internal sealed record ReviewInfo(string? Proposal,string Description,string? Job,string? State,
        bool Candidate,string? Station,string? Probe,string? TargetProposal);
    internal ReviewInfo ReviewState()
    {
        lock (_gate) return new(_proposal,Description,_job,JobState,CandidateRun,Station,ProbeDescription,
            _job == null ? null : _trials.GetValueOrDefault(_job)?.Proposal);
    }
    internal bool EvidenceGranted => _evidence;
    internal string GrantLabel => _data != null
        ? $"{_data.Points.Title}   {_from:G8} 至 {_to:G8} {_data.Points.Unit}\n" +
            (_eventsOnly ? "仅关联事件" : _imageOnly ? "仅趋势图" : _baseline != null ? "两条序列的统计、原始点和差值" :
                _raw ? "统计和原始点" : "仅区间统计")
        : _resources ? _propose ? "资源策略与设备占用块提案" : "只读资源策略与设备占用块"
        : _flow ? _evidence ? "流程编排、仿真申请和试跑明细" : "流程编排和静态检查"
        : _simulate ? "工程提案和仿真申请" : _propose ? "工程读取和提案" : "只读工程快照";
    internal bool FlowGranted => _flow;
    internal string? Pending { get { lock (_gate) return _proposal; } }
    private readonly DateTimeOffset _deadline = DateTimeOffset.UtcNow.AddMinutes(15);
    internal DateTimeOffset? Expiry => Http is {Development:true} ? null : _deadline;

    internal StudioShare(string storage, Action changed, VisualProject? snapshot = null, bool propose = false,
        bool simulate = false, DataAnalysis? data = null, bool raw = false, double from = 0, double to = 0, DriverEdit? driver = null,
        bool imageOnly = false, DataAnalysis? baseline = null, bool eventsOnly = false,
        bool flow = false, bool evidence = false, WorkflowStore? workflow = null, bool allowRequirements = false,
        bool resources = false)
    {
        Workflow = workflow;
        _sources = workflow?.Current.Sources;
        _allowRequirements = allowRequirements;
        if (workflow != null && (simulate || raw || flow || evidence || eventsOnly || imageOnly || baseline != null) ||
            allowRequirements && (workflow == null || !propose))
            throw new InvalidDataException("工作流授权与工程、驱动、数据分析分开。");
        Driver = driver;
        if (driver?.Draft.Definition != null)
        {
            if (driver.Method != driver.Draft.Method) throw new InvalidDataException("只能共享当前选定的型号和方法。");
            _ = driver.Draft.Primitive;
        }
        if (driver != null) _ = driver.Original;
        _resources = resources;
        if (resources && (snapshot?.Program == null || simulate || raw || flow || evidence ||
            propose && !snapshot.Program.Environment.Segmented))
            throw new InvalidDataException("设备占用块提案需要分段测试程序，资源共享仅允许静态检查。");
        if (new object?[] {snapshot,data,driver,workflow}.Count(x => x != null) != 1 || snapshot != null && !resources && !SimulationWorker.Allowed(snapshot))
            throw new InvalidDataException("仅支持内置负载扫描与算术工程，或单独授权的数据选区。");
        if (data != null && data.Points.Range(from,to).First < 0) throw new InvalidDataException("没有选中数据点。");
        if ((imageOnly || eventsOnly) && (data == null || raw || imageOnly && eventsOnly) ||
            baseline != null && (!raw || data == null || !data.Comparable(baseline) || baseline.Points.Range(from,to).First < 0))
            throw new InvalidDataException("对比或选区授权无效。");
        _baseline = baseline;
        if (flow && (!propose || snapshot == null || snapshot.Blocks.Any(b => b.Spec != "" || b.Disabled)) ||
            evidence && (!simulate || snapshot == null))
            throw new InvalidDataException("流程编排要求启用全部步骤、使用固定规格，试跑明细需要仿真权限。");
        _flow = flow;
        _evidence = evidence;
        _eventsOnly = eventsOnly;
        Snapshot = snapshot;
        _data = data;
        _raw = raw;
        _imageOnly = imageOnly;
        _from = from;
        _to = to;
        _changed = changed;
        _propose = propose;
        _simulate = simulate;
        _audit = Path.Combine(storage,"collaboration","audit.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(_audit)!);
        Audit("open");
        if (_auditFailed) throw new IOException("无法记录协作审计。");
        _pipe = new(StudioLink.PipeName(Instance),PipeDirection.InOut,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        _stop.Token.Register(() => { _pipe.Dispose(); _changed(); });
        Completion = Task.Run(Serve);
    }

    private void Audit(string name,string? operation=null,string? digest=null)
    {
        try
        {
            using var file = new FileStream(_audit, FileMode.Append, FileAccess.Write, FileShare.Read);
            if (file.Length >= 8 << 20) throw new IOException();
            JsonSerializer.Serialize(file,new { utc=DateTimeOffset.UtcNow,instance=Instance,action=name,version=_version,
                operation=operation == null ? null : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(operation))),digest,station=Station,flow=_flow,evidence=_evidence,
                workflow=Workflow?.Current.Id,allowRequirements=_allowRequirements,resources=_resources,propose=_propose,
                transport=Http!=null || name is "start-http" or "start-workflow-development" ? "http":_connected?"stdio":null });
            file.WriteByte(10);
            file.Flush(true);
        }
        catch (Exception) { _auditFailed = true; }
    }

    internal void StartHttp(int port,string? executable=null,bool development=false)
    {
        lock (_gate)
        {
            if (Closed || _connected || Http!=null) throw new InvalidOperationException("请先停止当前共享。");
            if (development && (Workflow==null || !_allowRequirements || port!=StudioLink.DefaultHttpPort))
                throw new InvalidOperationException("本机开发模式仅用于固定端口上的工作流协作。");
            Audit(development?"start-workflow-development":"start-http");
            if (_auditFailed) throw new IOException("无法记录协作审计。");
            Http=new StudioHttp(Instance,_deadline,port,_stop,executable,development);
            if (development) _stop.CancelAfter(Timeout.InfiniteTimeSpan);
        }
        _changed();
    }

    private async Task Serve()
    {
        try
        {
            await _pipe.WaitForConnectionAsync(_stop.Token);
            StudioHttp? http;
            lock (_gate)
            {
                http=Http;
                _connected=http==null;
            }
            if (http!=null) await http.Confirm(_pipe,_stop.Token);
            _changed();
            while (!Closed)
            {
                var request = await StudioLink.Receive<Request>(_pipe,_stop.Token);
                // Only the explicitly started development bridge was approved at launch.
                // Keep "waiting for client" distinct from a successful bind.
                if (http!=null && !Connected)
                {
                    lock (_gate)
                    {
                        _connected=true;
                        if (http.Development) _approved=true;
                    }
                    _changed();
                }
                var response = Handle(request);
                _stop.Token.ThrowIfCancellationRequested();
                await StudioLink.Send(_pipe,response,_stop.Token);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or JsonException or InvalidDataException) { }
        finally
        {
            Dispose();
            if (Http!=null) await Http.Completion;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        lock (_gate)
        {
            if (_connected) Audit("disconnect");
            _connected = _approved = false;
            _candidate = null;
            _generation = null;
            _running?.Cancel();
        }
    }

    internal void Approve()
    {
        lock (_gate)
        {
            if (!Connected || _approved) return;
            Audit("approve");
            _approved = !_auditFailed;
        }
        _changed();
    }

    private string[] Tools => !Approved ? [] : _resources
        ? ["ate_context","ate_program_resources","ate_check",.._propose ? new[]{"ate_device_blocks_propose","ate_proposal"} : []]
        : Workflow != null ? WorkflowTools : Driver != null
        ? ["ate_context","ate_read","ate_driver_propose","ate_proposal","ate_driver_probe","ate_job","ate_cancel"] : _data == null
        ? ["ate_context","ate_catalog","ate_read","ate_check",.._propose ? new[] { "ate_test_propose","ate_domain_propose","ate_proposal" } : [],
            .._simulate ? new[] { "ate_simulate","ate_job","ate_cancel" } : [],.._evidence ? new[] { "ate_evidence" } : []]
        : _eventsOnly ? ["ate_context","ate_evidence"]
        : _imageOnly ? ["ate_context","ate_data_analyze","ate_data_plot"]
        : ["ate_context","ate_read","ate_data_analyze",.._raw ? new[] { "ate_evidence" } : []];

    private static Reply Error(string code) => new([],JsonSerializer.SerializeToElement(new { code }),code);
    private static Reply Ok(object result) => new([],JsonSerializer.SerializeToElement(result),null);

    private Reply Handle(Request request)
    {
        lock (_gate)
        {
            try
            {
                if (request.Name == "list") return new(Tools,JsonSerializer.SerializeToElement(new {}),null);
                if (!Tools.Contains(request.Name)) return Error("OUT_OF_SCOPE");
                var args = request.Arguments;
                bool Fields(params string[] keys) => args.ValueKind == JsonValueKind.Object &&
                    args.EnumerateObject().Count() == keys.Length && keys.All(k => args.TryGetProperty(k,out _));
                string Get(string key) => args.GetProperty(key).GetString() ?? throw new InvalidDataException();
                string name = request.Name;
                if (Workflow != null) return HandleWorkflow(name,args,Workflow);
                if (name is "ate_cancel" or "ate_job" or "ate_proposal")
                {
                    if (!Fields("operation")) return Error("OUT_OF_SCOPE");
                    string op = Get("operation");
                    if (!_operations.TryGetValue(op,out var recorded) ||
                        (name == "ate_proposal") == (recorded.Request.StartsWith("ate_simulate/") || recorded.Request.StartsWith("ate_driver_probe/"))) return Error("OUT_OF_SCOPE");
                    if (name == "ate_cancel") CancelJob(op);
                    return State(op);
                }
                Audit(name);
                if (_auditFailed) return Error("AUDIT_UNAVAILABLE");
                if (name == "ate_context" && Fields()) return Ok(new
                {
                    version=_version, document=_resources ? "resources" : Driver != null ? "driver" : _data == null ? "project" : "series",
                    actions=Tools, expires=Expiry, flowEdits=_flow, trialEvidence=_evidence,
                    remainingOperations=32-_operations.Count
                });
                if (Get("version") != _version) return Error("STALE_BASE");
                if (_data != null) return ReadData(name,args);
                if (Driver != null && name == "ate_read" && Fields("version"))
                    return Ok(new { version=_version, Driver.Method, Driver.Signature, expected=Driver.Expected,
                        source=Driver.Original, service=Driver.Service });
                var project = Snapshot!;
                if (name == "ate_catalog" && Fields("version")) return Ok(FlowEdits.Catalog(project,_flow));
                if (name == "ate_evidence" && _evidence && Fields("version","operation","offset","count"))
                    return TrialPage(Get("operation"),args.GetProperty("offset").GetInt32(),args.GetProperty("count").GetInt32());
                if (name is "ate_check" or "ate_read" or "ate_program_resources" && Snapshot != null)
                {
                    bool hasItem = name=="ate_program_resources" && args.TryGetProperty("item",out _);
                    if (hasItem ? Fields("version","item","proposal") : Fields("version","proposal"))
                    {
                        if (Get("proposal") != _proposal || _candidate == null) return Error("STALE_BASE");
                        project = _candidate;
                    }
                    else if (!(hasItem ? Fields("version","item") : Fields("version"))) return Error("OUT_OF_SCOPE");
                    if (name=="ate_program_resources") return ReadResources(project,hasItem?Get("item"):null);
                    if (name == "ate_check")
                    {
                        try { VisualRun.Check(project); }
                        catch (Exception e) when (e is not OutOfMemoryException)
                        { return Ok(new { valid=false, executed=false, simulatable=false, reason="INVALID_PROJECT" }); }
                        return Ok(new { valid=true, executed=false, simulatable=_simulate && SimulationWorker.Allowed(project) });
                    }
                    if (!SimulationWorker.Allowed(project)) return Error("OUT_OF_SCOPE");
                    return Ok(new { version=_version, nodes=project.Blocks.Select(b => new
                    {
                        b.Id, kind=b.Kind.ToString(), b.Parent, b.Input, b.InputB, b.Unit, b.Disabled,
                        title=_flow ? b.Title : null,
                        b.Value, sweep=b.Kind == BlockKind.Sweep ? VisualRun.CheckParameters(b) : null,
                        bound=b.Spec != "", project.Resolve(b).Low, project.Resolve(b).High
                    }) });
                }
                string operation = Get("operation");
                if (operation.Length is < 1 or > 64 || !operation.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
                    return Error("INVALID_EDIT");
                string body = name + "/" + RequestDigest(args);
                if (_operations.TryGetValue(operation,out var prior))
                    return prior.Request == body ? State(operation) : Error("OPERATION_CONFLICT");
                if (_operations.Count >= 32) return Error("CAPACITY");
                Audit("request",operation,body);
                if (_auditFailed) return Error("AUDIT_UNAVAILABLE");
                if (Driver != null) return DriverRequest(name,args,operation,body);
                if (name=="ate_device_blocks_propose")
                {
                    if (!Fields("version","operation","item","ranges")) return Error("OUT_OF_SCOPE");
                    if (_proposal!=null) return Error("WORKSPACE_BUSY");
                    var program=project.Program!;
                    var item=program.Items.Single(i=>i.Id==Get("item"));
                    var updated=item.ArrangeDevices(Get("ranges"));
                    var before=item.DeviceRanges();
                    var after=updated.DeviceRanges();
                    if (before==after) return Error("INVALID_EDIT");
                    var candidate=(program with { Items=[..program.Items.Select(i=>i==item?updated:i)] }).Apply(project);
                    VisualRun.Check(candidate);
                    static string Show(string ranges) => ranges=="" ? "整项占用" : ranges;
                    Description=$"测试项 {item.Id} 的全部调用 · 设备占用块（编号、首步、末步）\n原范围\n{Show(before)}\n新范围\n{Show(after)}\n块结束时交还设备，持续输出会自动关闭并复核。";
                    _candidate=candidate;
                    _proposal=operation;
                }
                else if (name == "ate_simulate" && (Fields("version","operation","station") || Fields("version","operation","station","proposal")))
                {
                    string station = Get("station");
                    if (JobState is "LOCAL_REVIEW_REQUIRED" or "RUNNING" or "STOPPING") return Error("WORKSPACE_BUSY");
                    if (args.TryGetProperty("proposal",out _) && (_candidate == null || Get("proposal") != _proposal ||
                        !SimulationWorker.Allowed(_candidate))) return Error("UNSUPPORTED_RUN");
                    var trial = args.TryGetProperty("proposal",out _) ? _candidate! : project;
                    if (!StationPlan.For(trial).Ids.Contains(station)) return Error("UNSUPPORTED_RUN");
                    VisualRun.Check(trial);
                    _trial = trial;
                    _trials.Add(operation,new(station,CandidateRun ? _proposal : null));
                    Station = station;
                    _job = operation;
                }
                else if (_flow && name == "ate_test_propose" && (Fields("version","operation","actions","reason") ||
                    Fields("version","operation","actions","reason","basedOn")))
                {
                    if (JobState is "LOCAL_REVIEW_REQUIRED" or "RUNNING" or "STOPPING") return Error("WORKSPACE_BUSY");
                    string? priorId = args.TryGetProperty("basedOn",out _) ? Get("basedOn") : null;
                    if (priorId != _proposal) return Error(priorId == null ? "WORKSPACE_BUSY" : "STALE_BASE");
                    var change = FlowEdits.Build(project,_candidate ?? project,args);
                    if (priorId != null) Set(priorId,"SUPERSEDED");
                    _candidate = change.Project;
                    _proposal = operation;
                    Description = change.Description;
                }
                else
                {
                    if (_proposal != null) return Error("WORKSPACE_BUSY");
                    string node = Get("node");
                    var block = project.Blocks.Single(b => b.Id == node);
                    if (block.Spec != "" || block.Kind != BlockKind.Check || block.Disabled) return Error("INVALID_EDIT");
                    VisualProject candidate;
                    string change;
                    if (name == "ate_test_propose" && Fields("version","operation","node","low","high"))
                    {
                        double low = args.GetProperty("low").GetDouble(), high = args.GetProperty("high").GetDouble();
                        candidate = project with { Blocks = project.Blocks.Select(b => b.Id == node ? b with { Low=low,High=high } : b).ToArray() };
                        change = $"{node}   [{block.Low:R}, {block.High:R}] → [{low:R}, {high:R}] {block.Unit}" +
                            (low < block.Low || high > block.High ? "    ⚠ 放宽判定范围" : "");
                    }
                    else if (name == "ate_domain_propose" && Fields("version","operation","node"))
                    {
                        candidate = ComponentAuthor.Extract(project,[node],"shared",1,"reading","读数判定").Apply(project);
                        change = $"{node}   提取为 shared / reading v1，增加本地组件引用、读数与判定视图";
                    }
                    else return Error("INVALID_EDIT");
                    VisualRun.Check(candidate);
                    _candidate = candidate;
                    _proposal = operation;
                    Description = change;
                }
                _operations.Add(operation,(body,"LOCAL_REVIEW_REQUIRED"));
                _changed();
                return State(operation);
            }
            catch (FlowEdits.Invalid e)
            {
                return new([],JsonSerializer.SerializeToElement(new { code="INVALID_EDIT",action=e.Action,field=e.Field }),"INVALID_EDIT");
            }
            catch (Exception e) when (e is not OutOfMemoryException) { return Error("INVALID_EDIT"); }
        }
    }

    private Reply ReadResources(VisualProject project,string? item)
    {
        var program=project.Program!;
        var env=program.Environment;
        bool? Authorized(DeviceRole? role)
        {
            if (role==null) return null;
            try { DeviceHost.Current.Authorize([role.Driver],env.Segmented); return true; }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
            { return false; }
        }
        static Reply Result(object data)
        {
            var response=Ok(data);
            return JsonSerializer.SerializeToUtf8Bytes(response).Length<=256<<10 ? response : Error("LOCAL_VIEW_ONLY");
        }
        if (item==null) return Result(new
        {
            version=_version, segmented=env.Segmented,
            resources=env.Resources.Concat((project.DeviceRoles??[]).Where(d=>!env.Resources.Any(r=>r.Role==d.Id))
                .Select(d=>new ResourceRule(d.Id,ResourceLifetime.Run))).Select(r=>
            {
                var role=project.DeviceRoles?.SingleOrDefault(d=>d.Id==r.Role);
                var grant=role?.Driver.Domain.Leases(role.Driver,role.Link);
                return new { role=r.Role,lifetime=r.Lifetime.ToString(),group=r.Group,holdUntilClose=r.HoldUntilClose,
                    authorizedInStudio=Authorized(role),scopes=grant?.Scopes.ToString(),independentChannels=grant?.IndependentChannels,
                    passiveReads=grant?.PassiveReads,restore=grant?.Restore.Select(p=>new {write=p.Write,read=p.Read}),
                    output=grant?.Output };
            }),
            items=program.Items.Select(i=>new {id=i.Id,locked=i.Library!=null,blocks=i.Body.Count(p=>p.DeviceScope)})
        });
        var method=program.Items.Single(i=>i.Id==item);
        return Result(new { version=_version,item,locked=method.Library!=null,ranges=method.DeviceRanges(),
            otherCallCount=(program.OtherFlows??[]).Sum(f=>f.Setup.Concat(f.Main).Count(c=>c.Method==item)),
            calls=program.Flow.Setup.Concat(program.Flow.Main).Where(c=>c.Method==item)
                .Select(c=>new {id=c.Node.Id,roles=c.Roles}),
            steps=method.Body.Select(p=>new {id=p.Node.Id,parent=p.Node.Parent,kind=p.Node.Kind.ToString(),
                deviceScope=p.DeviceScope,disabled=p.Node.Disabled,role=StationPlan.Role(p.Node),action=p.Node.Action?.Method}) });
    }

    private Reply ReadData(string name,JsonElement args)
    {
        var points = _data!.Points;
        int fields = args.EnumerateObject().Count();
        bool Current() => _data.IsCurrent() && _baseline?.IsCurrent() != false;
        if (!Current()) return Error("CONTEXT_CHANGED");
        if (_eventsOnly)
        {
            if (name != "ate_evidence" || fields != 4 || args.GetProperty("kind").GetString() != "events")
                return Error("OUT_OF_SCOPE");
            int start = args.GetProperty("offset").GetInt32(), size = args.GetProperty("count").GetInt32();
            if (start < 0 || size is < 1 or > 100) return Error("OUT_OF_SCOPE");
            var events = _data.EventsFor(_from,_to,_stop.Token);
            if (!Current()) return Error("CONTEXT_CHANGED");
            return Ok(new { version=_version,scope="selected calls only",coverage=_data.Station.Log.Source.ToString(),
                complete=_data.Station.Log.Complete,more=(long)start+size < events.Length,
                events=events.Skip(start).Take(size).Select((e,i) => new
                {
                    position=start+i,kind=e.Kind switch
                    {
                        "ActionIntent" or "ActionRetired" or "CleanupIntent" or "CleanupRetired" or
                        "Diagnostic" or "CleanupDiagnostic" or "CleanupRegistered" => e.Kind, _ => "Other"
                    },
                    level=e.Level.ToString(),state=e.State?.ToString(),verdict=e.Verdict?.ToString()
                }) });
        }
        if (_imageOnly)
        {
            if (name == "ate_data_analyze" && fields == 1)
                return Ok(new { analysisId = _plot ??= Guid.NewGuid().ToString("N") });
            if (name != "ate_data_plot" || fields != 2 || _plot == null ||
                args.GetProperty("analysisId").GetString() != _plot) return Error("OUT_OF_SCOPE");
            byte[] png = CurveImage.Render(points,_from,_to,_stop.Token);
            if (!_data.IsCurrent()) return Error("CONTEXT_CHANGED");
            return png.Length <= 128 << 10 ? Ok(new { png=Convert.ToBase64String(png) }) : Error("LOCAL_VIEW_ONLY");
        }
        if (name == "ate_read" && fields == 1) return Ok(new { version=_version,points.Unit,from=_from,to=_to,comparison=_baseline != null,
            axis=points.PeriodMs == null ? "ordinal" : "time_ms" });
        if (name == "ate_data_analyze" && fields == 3)
        {
            double from = args.GetProperty("from").GetDouble(), to = args.GetProperty("to").GetDouble();
            if (from < _from || to > _to || !_raw && (from != _from || to != _to)) return Error("OUT_OF_SCOPE");
            var stats = DataAnalysis.Calculate(points,from,to,_stop.Token);
            var reference = _baseline == null ? null : DataAnalysis.Calculate(_baseline.Points,from,to,_stop.Token);
            return Current() ? Ok(new { version=_version,stats,reference }) : Error("CONTEXT_CHANGED");
        }
        if (name != "ate_evidence" || !_raw || fields != 3) return Error("OUT_OF_SCOPE");
        int offset=args.GetProperty("offset").GetInt32(), count=args.GetProperty("count").GetInt32();
        var (a,b) = points.Range(_from,_to);
        if (offset < 0 || count is < 1 or > 200 || offset > b-a+1-count) return Error("OUT_OF_SCOPE");
        var rows = Enumerable.Range(a+offset,count).Select(i =>
            new { x=points.Position(i),value=points[i],state=points.State(i).ToString(),
                difference=_baseline == null ? null : _data.Difference(_baseline,i,_from,_to) }).ToArray();
        return Current() ? Ok(new { version=_version,points=rows }) : Error("CONTEXT_CHANGED");
    }

    private static string RequestDigest(JsonElement arguments)
    {
        object Canonical(JsonElement element) => element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject().OrderBy(p => p.Name,StringComparer.Ordinal)
                .ToDictionary(p => p.Name,p => Canonical(p.Value)),
            JsonValueKind.Array => element.EnumerateArray().Select(Canonical).ToArray(),
            _ => element
        };
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(Canonical(arguments))));
    }

    private Reply TrialPage(string id,int offset,int count)
    {
        if (!_trials.TryGetValue(id,out var trial) || trial.Details is not { } details ||
            offset < 0 || offset >= details.Steps.Length || count is < 1 or > TrialEvidence.PageSize)
            return Error("OUT_OF_SCOPE");
        return Ok(new { version=_version,operation=id,station=trial.Station,proposal=trial.Proposal,
            source="built-in simulation",execution=details.Execution,verdict=details.Verdict,complete=details.Complete,
            total=details.Steps.Length,offset,more=offset+count<details.Steps.Length,steps=details.Steps.Skip(offset).Take(count) });
    }

    private Reply State(string id)
    {
        string state = _operations[id].State;
        if (!_auditFailed && _trials.TryGetValue(id,out var trial) && trial.Details is { } details)
            return Ok(new { operation=id,state,station=trial.Station,proposal=trial.Proposal,
                execution=details.Execution,verdict=details.Verdict,complete=details.Complete,
                total=details.Steps.Length,skipped=details.Steps.Count(s => s.State == "Skipped"),
                failures=details.Steps.Count(s => s.Verdict == "Fail" || s.State is "TimedOut" or "Error") });
        return Ok(new { operation=id,state });
    }
    internal void CancelJob(string id)
    {
        lock (_gate)
        {
            if (_job != id || JobState is not ("LOCAL_REVIEW_REQUIRED" or "RUNNING")) return;
            if (JobState == "LOCAL_REVIEW_REQUIRED") Set(id,"CANCELLED");
            else { Set(id,"STOPPING"); _running?.Cancel(); }
            Audit("cancel",id);
        }
    }

    private void Set(string id,string state)
    {
        _operations[id] = (_operations[id].Request,state);
        _changed();
    }

    internal void Decide(string id, bool accept, Action<VisualProject> apply)
    {
        lock (_gate)
        {
            if (!Approved || _proposal != id || _candidate == null) throw new InvalidOperationException("提案已变化，请重新核对。");
            if (JobState is "RUNNING" or "STOPPING") throw new InvalidOperationException("请等待仿真结束。");
            Audit(accept ? "apply" : "reject",id,_candidate.Digest());
            if (accept && _auditFailed) throw new IOException("无法记录协作审计。");
            if (accept) apply(_candidate);
            if (CandidateRun && _job != null && JobState == "LOCAL_REVIEW_REQUIRED") Set(_job,"CANCELLED");
            _proposal = null;
            _candidate = null;
            Set(id,accept ? "APPLIED" : "REJECTED");
        }
    }

    internal void DecideJob(string id,bool accept)
    {
        lock (_gate)
        {
            if (!Approved || _job != id || JobState != "LOCAL_REVIEW_REQUIRED")
                throw new InvalidOperationException("试跑申请已变化，请重新核对。");
            Audit(accept ? "simulate" : "reject-job",id,_trial?.Digest() ?? _operations[id].Request);
            if (!accept) { Set(id,"REJECTED"); return; }
            if (_auditFailed) throw new IOException("无法记录协作审计。");
            _running = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            Set(id,"RUNNING");
            var input = new SimulationWorker.SimulationInput(_trial, Station ?? "A", _probe,_evidence,
                _probe == null ? null : SimulationWorker.Approval.Freeze(_version, _probe));
            var token = _running.Token;
            Worker = Task.Run(async () =>
            {
                var result = await SimulationWorker.Run(input,token);
                lock (_gate)
                {
                    _running?.Dispose();
                    _running = null;
                    Audit(result.State,id);
                    if (!Closed && !_auditFailed && !token.IsCancellationRequested && _evidence && result.Details != null)
                        _trials[id] = _trials[id] with { Details=result.Details };
                    Set(id,result.State);
                }
            });
        }
    }
}
