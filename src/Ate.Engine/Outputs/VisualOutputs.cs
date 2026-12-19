using Ate.Visual;
using Ate.Components;
using SimpleSharp.TestEngine;

namespace Ate.Outputs;

// A per-station observer. The same projection handles live notifications and verified historical steps.
public sealed class VisualOutputs
{
    private readonly record struct Observation(NodeEvent Event, TestStepResult? Step, long Revision);
    private readonly Dictionary<string,List<Observation>> _events = [];
    private readonly Dictionary<string,OutputPort[]> _ports;
    private readonly HashSet<string> _active = [];
    private readonly string _serial;
    private readonly RecordSet[] _tables;
    private Guid _batch, _run;
    private string _station = "";
    private long _revision;
    private TestRunResult? _finished;
    public Guid Batch => _batch;

    public VisualOutputs(VisualProject project, string serial) : this(project,serial,false) { }

    private VisualOutputs(VisualProject project, string serial, bool archived)
    {
        _serial = serial;
        _tables = project.Tables ?? [];
        _ports = OutputCatalog.Declared(project)
            .Select(p => archived ? p with { Type = p.Type.ArchivedType() } : p)
            .GroupBy(p => p.Instance).ToDictionary(g => g.Key,g => g.ToArray());
    }

    public void Observe(NodeEvent e) => Add(e,null);

    private void Add(NodeEvent e, TestStepResult? step)
    {
        if (_station == "") { _station = e.Station; _batch = e.Batch; _run = e.Run; }
        if ((_batch,_run,_station) != (e.Batch,e.Run,e.Station) || _finished != null)
            throw new InvalidDataException("运行身份不一致或已经结束");
        if (e.Before) { _active.Add(e.Block.Id); return; }
        _active.Remove(e.Block.Id);
        _revision++;
        if (!_ports.ContainsKey(e.Block.Id)) return;
        if (!_events.TryGetValue(e.Block.Id,out var list)) _events[e.Block.Id] = list = [];
        list.Add(new(e,step,_revision));
    }

    public static VisualOutputs Read(ArchivedRun record)
    {
        if (!record.IntegrityVerified || record.Snapshot is not { } project || record.Run.PlanId != VisualRun.PlanId ||
            record.Run.Inputs.GetValueOrDefault("sourceHash")?.Text != project.Digest())
            throw new InvalidDataException("归档未通过完整性校验或没有可读的工程快照");
        var run = record.Run;
        var reader = new VisualOutputs(project,run.DutId,archived:true)
        {
            _batch = run.CampaignId ?? throw new InvalidDataException("归档缺少批次标识"),
            _run = run.StationRunId, _station = run.StationId
        };
        var blocks = project.Blocks.ToDictionary(b => b.Id);
        var waves = record.Traces.ToDictionary(t => t.Source);
        var steps = run.Steps.Where(s => s.State == TestStepState.Completed && s.Outputs.ContainsKey("node"));
        foreach (var step in steps.OrderBy(s => s.RetiredAtTimestamp))
        {
            var fields = step.Outputs;
            if (!blocks.TryGetValue(fields["node"].Text!,out var b)) throw new InvalidDataException("归档节点与快照不符");
            Trace? wave = null;
            if (fields.TryGetValue("wave",out var key) &&
                (!Guid.TryParse(key.Text,out var id) || !waves.TryGetValue(id,out wave) ||
                 wave.Run != run.StationRunId || wave.Channel != (project.InstrumentSampling(b)?.Channel ?? b.Id)))
                throw new InvalidDataException("波形引用与运行或节点不符");
            ComponentResult? component = null;
            if (b.Component is { } call)
            {
                var node = project.ResolveComponent(call);
                var pin = project.Libraries!.Single(l => l.Pin.Id == call.Package).Pin;
                var scope = InspectionSet.Binding(project,b);
                if (fields.GetValueOrDefault("basis")?.Text != scope?.Basis ||
                    fields.GetValueOrDefault("rules")?.Text != scope?.Rules ||
                    fields.GetValueOrDefault("clause")?.Text != node.Clause ||
                    fields.GetValueOrDefault("digest")?.Text != pin.Digest || fields.GetValueOrDefault("library")?.Text != pin.ToString() ||
                    fields.GetValueOrDefault("component")?.Text != call.Node ||
                    fields.GetValueOrDefault("extension")?.Text != node.Managed?.ToString() ||
                    fields.GetValueOrDefault("extensionHash")?.Text != node.Managed?.Module.Digest)
                    throw new InvalidDataException("组件调用与冻结接口不符");
                component = new(node.Outputs.ToDictionary(o => o.Key,o => fields["out_" + o.Key]),step.Verdict)
                    { Lines=ComponentLine.Read(fields).ToArray(),Notices=ComponentResult.ReadNotices(fields) };
            }
            reader.Add(new(run.StationId,project.Resolve(b),false,fields.GetValueOrDefault("value")?.Number ?? 0,step.Verdict)
            {
                Batch = reader.Batch, Run = run.StationRunId, Invocation = step.Invocation.InvocationId, Capture = wave, Component = component
            },step);
        }
        reader._finished = run;
        return reader;
    }

    public static OutputFrame History(ArchivedRun record)
    {
        var reader = Read(record);
        return new(reader.Batch,reader.Snapshots(),historical:true);
    }

    public static OutputFrame Frame(IEnumerable<VisualOutputs> stations)
    {
        var readers = stations.Where(s => s._station != "").ToArray();
        return new(readers.FirstOrDefault()?.Batch ?? Guid.Empty,readers.SelectMany(s => s.Snapshots()),
            readers.SelectMany(s => s._active.Select(inst => (s._station,inst))));
    }

    private IEnumerable<OutputSnapshot> Snapshots()
    {
        OutputIdentity Id(OutputPort p, Guid invocation, long revision) =>
            new(_batch,_run,_station,p.Instance,p.Output,invocation,revision);
        foreach (var p in _ports[OutputCatalog.Run])
        {
            bool completed = _finished is { State:TestRunState.Completed, EvidenceComplete:true };
            TestValue? value = p.Output switch
            {
                "progress" => TestValue.Record(new Dictionary<string,TestValue>
                {
                    ["done"] = TestValue.Numeric(_revision),
                    ["total"] = completed ? TestValue.Numeric(_revision) : TestValue.Null
                }),
                "verdict" => _finished == null ? null :
                    TestValue.String((completed ? _finished.Verdict : TestVerdict.Indeterminate).ToString()),
                "state" => TestValue.String(_finished == null ? "运行中" : completed ? "已完成" : "待复核"),
                _ => TestValue.String(_serial)
            };
            yield return new(Id(p,_run,_revision + (_finished != null ? 1 : 0)),p.Type,value,
                completed ? _finished!.Verdict : TestVerdict.Indeterminate, value == null ? "等待判定" : "");
        }
        foreach (var (instance,list) in _events)
        {
            foreach (var port in _ports[instance])
            {
                if (port.Output == "values")
                {
                    var data = list.ToArray();
                    var b = data[0].Event.Block;
                    var key = b.Id + "/values";
                    for (int i = 0; i < data.Length; i++)
                    {
                        var at = data[i];
                        int length = i + 1;
                        yield return new(Id(port,at.Event.Invocation,at.Revision),port.Type,TestValue.String(key),
                            at.Event.ReadingVerdict,read: (_,ct) =>
                            {
                                var prefix = data.Take(length);
                                return new(key,b.Title,b.Unit,prefix.Select(o => o.Event.Value).ToArray(),b.Id,
                                    b.Judge ? new(b.Low,b.High) : null,prefix.Select(o => o.Event.ReadingVerdict).ToArray(),
                                    prefix.Select(o => o.Step).ToArray(),token:ct);
                            });
                    }
                    continue;
                }
                for (int i = 0; i < list.Count; i++)
                {
                    var call = list[i];
                    var e = call.Event;
                    var id = Id(port,e.Invocation,call.Revision);
                    if (e.Component != null && e.Component.Values.TryGetValue(port.Output,out var item))
                    {
                        var bound = e.Block.Component!.Inputs.Where(i => i.Table != null).Select(i => i.Table).ToHashSet();
                        var tables = _tables.Where(t => bound.Contains(t.Key)).ToArray();
                        yield return new(id,port.Type,item,e.Verdict,e.Component.Problem,
                            (key,ct) => RecordSet.Read(tables,key,ct,call.Step),notices:e.Component.Notices);
                    }
                    else if (port.Output == "wave")
                    {
                        if (e.Capture is not { } trace)
                        {
                            yield return new(id,port.Type,null,reason:"归档未保存原始波形",quality:OutputQuality.Unavailable);
                            continue;
                        }
                        string key = trace.Source.ToString("N");
                        yield return new(id,port.Type,TestValue.String(key),e.Verdict,read: (_,ct) =>
                            new(key,e.Block.Title,trace.Unit,trace.Samples,e.Block.Id,steps:[call.Step],
                                start:trace.FirstSample * trace.Period * 1000,periodMs:trace.Period * 1000,token:ct));
                    }
                    else yield return new(id,port.Type,OutputCell.Measure(e.Value,e.Block.Unit,e.ReadingVerdict,
                        $"第 {i+1} 次"),e.ReadingVerdict);
                }
            }
        }
    }
}
