using System.Diagnostics;
using System.Collections.Concurrent;
using SimpleSharp.TestEngine;
using Ate.Scripts;
using Ate.Components;
using Ate.Devices;

namespace Ate.Visual;

public sealed record NodeEvent(string Station, Block Block, bool Before, double Value, TestVerdict Verdict)
{
    internal VisualPosition? Position { get; init; }
    public TimeSpan Elapsed { get; init; }
    public Guid Batch { get; init; }
    public Guid Run { get; init; }
    public Guid Invocation { get; init; }
    public string? Variables { get; init; }
    internal PcsFinding[] Findings { get; init; } = [];
    internal Trace? Capture { get; init; }
    internal Components.ComponentResult? Component { get; init; }
    internal TestVerdict ReadingVerdict => Component != null && Block.Component is { Primary.Length:>0 } call
        ? Enum.Parse<TestVerdict>(Component.Values[call.Primary].Fields["verdict"].Text!) : Verdict;
}

public static partial class VisualRun
{
    public const string PlanId = "visual-bench";
    private sealed class Frame(VisualProject project, StationInput station, Guid batch, ExtensionExecution extensions)
    {
        public readonly ExtensionExecution Extensions = extensions;
        public StationPlan? Plan { get; init; }
        public DeviceExecution? Devices { get; init; }
        public IPanelSession? Panel { get; init; }
        public ExecutionSelection? Selection { get; init; }
        public CancellationToken Stop { get; init; }
        public int Remaining;
        public bool NormalExit() => Volatile.Read(ref Remaining) == 0 && !Stop.IsCancellationRequested;
        public readonly HashSet<string> ProtectedRoles = [];
        public readonly StationSubmission Submission = new();
        public ValueSpace? Values;
        public readonly ConcurrentDictionary<string,string> WaveIds = new();
        public readonly Guid Batch = batch;
        public readonly VisualProject Project = project;
        public readonly StationInput Station = station;
        public readonly ConcurrentDictionary<string, double> Numbers = new();
        public readonly ConcurrentDictionary<string, Signals.Signal> Waves = new();
        public readonly ConcurrentDictionary<string, bool> Passed = new();
        public int Next;
        public double Load;
        public double Supply = project.Nominal;
        public double Voltage => Supply - Load * (Project.Resistance + (Station.Id == Project.FaultStation ? 0.15 : 0));
    }

    private sealed class NativeStep(Instruction op, Dictionary<string, Frame> frames,
        Func<NodeEvent, CancellationToken, Task>? observe, Action<NodeEvent>? reading, bool scalar) : ITestStep
    {
        public async Task<TestStepOutput> ExecuteAsync(TestStepContext context, CancellationToken token)
        {
            var frame = frames[context.Invocation.StationId];
            var result = await Dispatch(frame, context, token);
            Interlocked.Decrement(ref frame.Remaining);
            return result;
        }

        private async Task<TestStepOutput> Dispatch(Frame frame, TestStepContext context, CancellationToken token)
        {
            if (frame.Selection is { Partial: true } selection && selection.Skipped.Contains(op.Node.Id))
            {
                var skipped = Skipped(frame, op.Node, scalar);
                if (!selection.Omitted.TryGetValue(op.Node.Id, out string? reason)) return skipped;
                var outputs = new Dictionary<string, TestValue>(skipped.Values)
                {
                    ["node"] = TestValue.String(op.Node.Id), ["title"] = TestValue.String(op.Node.Title),
                    ["omitted"] = TestValue.String(reason)
                };
                return new(outputs, TestVerdict.Indeterminate);
            }
            if(frame.Values is not { } values) return await Run(frame,context,token);
            var b=op.Node;
            try
            {
                if(!values.Cleaning(b.Id) && (op.Index < frame.Next || values.Stopped))
                {
                    values.Skip(b.Id);
                    frame.Numbers.TryRemove(b.Id,out _);
                    frame.Waves.TryRemove(b.Id,out _);
                    frame.WaveIds.TryRemove(b.Id,out _);
                    if(b.Wave) values.Capture(b.Id,null);
                    frame.Passed.TryRemove(b.Id,out _);
                    return Skipped(frame,b,scalar);
                }
                if(!await values.Before(b,context.Invocation.InvocationId,token)) return Skipped(frame,b,scalar);
                values.ResetReturnedOutputs(ref frame.Supply,ref frame.Load);
                await using var usage=await values.Operation(b,token);
                var result=await Run(frame,context,token);
                if(result.Values.TryGetValue("wave",out var wave)) values.Capture(b.Id,wave);
                var evidence=values.After(b,result.Verdict,context.Invocation.InvocationId);
                if(evidence!=null)
                {
                    var fields=new Dictionary<string,TestValue>(result.Values) { ["program"]=TestValue.String(evidence) };
                    return result with { Values=fields };
                }
                return result;
            }
            catch(Exception e) { values.Error(e); throw; }
        }

        private async Task<TestStepOutput> Run(Frame frame, TestStepContext context, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var b = op.Node;
            if (op.Index < frame.Next && frame.Values==null) return Skipped(frame,b,scalar);
            double input = b.Input == "" ? op.Argument : frame.Numbers[b.Input];
            input=frame.Values?.Input(b,input)??input;
            var watching=frame.Values?.Cleaning(b.Id)==true ? null : observe;
            NodeEvent Identify(NodeEvent e) => e with
            {
                Run = context.Invocation.StationRunId, Batch = frame.Batch, Invocation = context.Invocation.InvocationId,
                Variables=frame.Values?.Snapshot()
            };
            // Second-generation projects expose live raw output even without a custom page.
            var onStarting = frame.Project.Schema >= 2 ? reading : null;
            if (watching != null || onStarting != null)
            {
                var begin = Identify(new(frame.Station.Id,b,true,input,TestVerdict.NotEvaluated)
                    { Position = observe == null ? null : op.Position() });
                onStarting?.Invoke(begin);
                if (watching != null) await watching(begin,token);
            }
            token.ThrowIfCancellationRequested();
            bool monitored = observe != null || reading != null;
            long started = monitored ? Stopwatch.GetTimestamp() : 0;
            async Task Notify(NodeEvent e)
            {
                e = Identify(e);
                reading?.Invoke(e);
                if (watching != null) await watching(e, token);
            }
            if (b.Component != null)
                return await InvokeComponent(frame,b,context,scalar,monitored
                    ? e => Notify(e with { Elapsed=Stopwatch.GetElapsedTime(started) }) : null,token);
            if (b.Kind == BlockKind.Inspection)
            {
                var findings = frame.Project.Pcs!.Evaluate(PcsCatalog.Resolve(b), token);
                var state = PcsFinding.Overall(findings);
                if (monitored) await Notify(new(frame.Station.Id, b, false, 0, state)
                    { Elapsed = Stopwatch.GetElapsedTime(started), Findings = findings });
                return new(new Dictionary<string, TestValue>
                {
                    ["node"] = TestValue.String(b.Id), ["title"] = TestValue.String(b.Title),
                    ["findings"] = TestValue.List(findings.Select(row => row.Encode()))
                }, state);
            }
            var device = b.Device == "" || b.Kind == BlockKind.Device ? null : frame.Project.Devices.Single(d => d.Id == b.Device);
            var port = frame.Plan?.Port(frame.Station.Id, StationPlan.Role(b));
            if (device != null && port != null) device = port.Bind(device);
            double waitMs = 0;
            async Task<VirtualLease?> Acquire()
            {
                if (port == null) return null;
                var lease = await VirtualLease.EnterAsync(port.LeaseKey, token, context.Invocation, frame.Plan?.Waiting);
                waitMs = lease.WaitMs;
                return lease;
            }
            double ConvertReading(double raw) => device == null ? raw : SimDriver.Exchange(device, raw).Value;
            double value = input;
            TestValue? capture = null;
            Trace? trace = null;
            var output = new Dictionary<string, TestValue>();
            switch (b.Kind)
            {
                case BlockKind.Panel:
                    value = await frame.Panel!.ExecuteAsync(context, b.Panel!, input, output, token);
                    break;
                case BlockKind.Device:
                    // Reject a dynamic request before it creates a restoration obligation
                    // or enters the communication error path.
                    frame.Project.Composition?.Point(b.Device)?.CheckArgument(b.Action!.Method,input);
                    Task<DeviceResult> Invoke() => frame.Devices!.InvokeAsync(context, b, input, frame.ProtectedRoles, output, token, frame.NormalExit);
                    var result=await (frame.Values?.InvokeAsync(b,context.Invocation.InvocationId,Invoke,token)??Invoke());
                    value = result.Value;
                    if (result.Sampling is { } acquisition)
                    {
                        frame.Waves[b.Id] = new(result.Samples!, acquisition.PeriodSeconds * 1000, b.Unit);
                        capture = await RunData.WriteWaveAsync(context, result.Samples!, acquisition.PeriodSeconds,
                            acquisition.Channel, b.Unit, token, context.ArtifactDeviceSource(b.Device), instrument:acquisition);
                        if (monitored)
                            trace = new(Guid.Parse(capture.Text!), result.Samples!, acquisition.PeriodSeconds, b.Unit,
                                acquisition.Channel, Run:context.Invocation.StationRunId, Label:b.Title);
                    }
                    break;
                case BlockKind.Load:
                case BlockKind.Supply:
                case BlockKind.Retest:
                case BlockKind.Read:
                    using (await Acquire())
                    {
                        if (device != null) await SimDriver.WaitResponse(device, token);
                        if (b.Kind == BlockKind.Load) frame.Load = value = ConvertReading(input);
                        else if (b.Kind == BlockKind.Supply) frame.Supply = value = ConvertReading(input);
                        else value = ConvertReading(device?.Port switch { "GND" => 0, "VIN" => frame.Supply, _ => frame.Voltage });
                        if(b.Kind is BlockKind.Load or BlockKind.Supply) frame.Values?.SetDevice(b,value);
                    }
                    break;
                case BlockKind.Group:
                case BlockKind.Parallel:
                case BlockKind.Cleanup:
                case BlockKind.Call:
                case BlockKind.Repeat:
                case BlockKind.Sweep: break;
                case BlockKind.Continue:
                case BlockKind.Break: frame.Next = op.Exit; break;
                case BlockKind.IfInside:
                case BlockKind.IfOutside:
                    if ((input >= b.Low && input <= b.High) != (b.Kind == BlockKind.IfInside)) frame.Next = op.Exit;
                    break;
                case BlockKind.IfPass:
                case BlockKind.IfFail:
                    if (frame.Passed[b.Input] != (b.Kind == BlockKind.IfPass)) frame.Next = op.Exit;
                    break;
                case BlockKind.ErrorPercent: value = 100 * (input - b.Value) / b.Value; break;
                case BlockKind.Wait:
                    if(input is <0 or >86400000) throw new InvalidDataException("等待时间超出范围");
                    await Task.Delay(TimeSpan.FromMilliseconds(input), token); break;
                case BlockKind.Capture or BlockKind.Filter or BlockKind.Channel or BlockKind.Window:
                    Signals.Signal wave;
                    using (await Acquire())
                        wave = frame.Waves[b.Id] = Signals.Wave(frame.Project, b, frame.Waves.GetValueOrDefault(b.Input), token);
                    // Channel sources are already in the frozen project. Only new acquisitions need an artifact.
                    if (b.Kind == BlockKind.Capture)
                    {
                        capture = await RunData.WriteWaveAsync(context, wave.Values, wave.PeriodMs / 1000, b.Id, wave.Unit, token, sampling: b.Sampling);
                        if (monitored)
                            trace = new(Guid.Parse(capture.Text!), wave.Values, wave.PeriodMs / 1000, wave.Unit, b.Id,
                                Run: context.Invocation.StationRunId, Label: b.Title);
                    }
                    else value = wave.Values.Max(Math.Abs);
                    break;
                case BlockKind.Rms or BlockKind.Span or BlockKind.Spectrum or BlockKind.Mean
                    or BlockKind.Minimum or BlockKind.Maximum or BlockKind.StdDev or BlockKind.CrossingFrequency or BlockKind.DutyCycle:
                    value = Signals.Measure(b.Kind, frame.Waves[b.Input], token);
                    break;
                case BlockKind.Probe:
                    value = ProductModels.Resolve(frame.Project.Model, b).Read(input, b.Value, frame.Station.Id == frame.Project.FaultStation);
                    break;
                case BlockKind.Script: value = ScriptWorker.Calculate(b.Code, input, token); break;
                case BlockKind.Gain: value = input * b.Value; break;
                case BlockKind.Absolute: value = Math.Abs(input); break;
                case BlockKind.ConvertUnit:
                    value = input * ScalarMath.Factor(frame.Project.Blocks.Single(n => n.Id == b.Input).Unit, b.Unit)!.Value;
                    break;
                case var kind when ScalarMath.Binary(kind):
                    value = ScalarMath.Apply(kind, input, frame.Numbers[b.InputB!]);
                    break;
                case BlockKind.Constant:
                case BlockKind.Check:
                case BlockKind.Report:
                case BlockKind.Note: break;
                default: throw new InvalidDataException("未知步骤");
            }
            if (!double.IsFinite(value)) throw new InvalidDataException($"{b.Title} 结果无效");
            frame.Numbers[b.Id] = value;
            var verdict = TestVerdict.NotEvaluated;
            output["node"] = TestValue.String(b.Id);
            output["title"] = TestValue.String(b.Title);
            if (b.Kind != BlockKind.Panel || b.HasOutput) output["value"] = TestValue.Numeric(value);
            output["unit"] = TestValue.String(b.Unit);
            if (port != null)
            {
                output["resource"] = TestValue.String(port.Resource);
                output["channel"] = TestValue.String(port.Channel);
                output["waitMs"] = TestValue.Numeric(waitMs, "ms");
            }
            if (scalar)
                output["signal"] = b.Wave
                    ? TestValue.String(frame.WaveIds[b.Id] = capture?.Text ?? context.Invocation.InvocationId.ToString("N"))
                    : ComponentRules.Numeric(value,b.Unit);
            if (capture != null) output["wave"] = capture;
            if (b.Kind == BlockKind.Report) output["record"] = TestValue.String(b.Title);
            if (b.Judge)
            {
                bool pass = frame.Passed[b.Id] = value >= b.Low && value <= b.High;
                verdict = pass ? TestVerdict.Pass : TestVerdict.Fail;
                output["label"] = TestValue.String(b.Title);
                output["low"] = TestValue.Numeric(b.Low);
                output["high"] = TestValue.Numeric(b.High);
            }
            if (monitored) await Notify(new(frame.Station.Id, b, false, value, verdict)
                { Elapsed = Stopwatch.GetElapsedTime(started), Capture = trace });
            return new(output, verdict);
        }
    }

    private static (TestRegistry Registry, CompiledTestPlan Plan) Build(VisualProject project, int version,
        Dictionary<string, Frame> frames, Func<NodeEvent, CancellationToken, Task>? observe, Action<NodeEvent>? reading = null, StationPlan? stationsPlan = null,
        PublishedDebug? debug = null, DeviceExecution? devices = null, string? packageId = null,
        List<DataFiles.PlannedStep>? positions = null, ExecutionSelection? selection = null)
    {
        var program = Compile(project);
        foreach (var frame in frames.Values) frame.Remaining = program.Length;
        var layout = project.Program?.Expand();
        positions?.AddRange(program.Select(p => new DataFiles.PlannedStep(p.Index, p.Node.Id, p.Axes)));
        var registry = DeviceExecution.Registry(project, devices?.Providers ?? []);
        var timeout = TimeSpan.FromMinutes(project.TimeoutMinutes ?? 10);
        var flows = new ComponentFlows(project,program,registry);
        var steps = program.Select((op, index) =>
        {
            ITestStep Create() => new NativeStep(op,frames,observe,reading,flows.Scalar(index));
            if (op.Node.Component != null) return flows.Publish(op,Create,timeout);
            flows.Units(flows.Scalars(op));
            string type = $"visual.{index}";
            var role = op.Node.Kind == BlockKind.Device ? project.DeviceRoles!.Single(r => r.Id == op.Node.Device) : null;
            var primitive = role == null ? null : role.Driver.Domain.Resolve(op.Node.Action);
            var registration = new TestStepRegistration(type, 1, [],
                [new("node", TestValueKind.Text, false), new("title", TestValueKind.Text, false), new("value", TestValueKind.Number, false),
                 new("label", TestValueKind.Text, false), new("record", TestValueKind.Text, false), new("unit", TestValueKind.Text, false),
                 new("low", TestValueKind.Number, false), new("high", TestValueKind.Number, false),
                 new("resource", TestValueKind.Text, false), new("channel", TestValueKind.Text, false),
                 new("waitMs", TestValueKind.Number, false, Unit: "ms"),
                 new("wave", TestValueKind.Artifact, false), PcsFinding.Schema, ..flows.Scalars(op),
                 ..selection?.Omitted.ContainsKey(op.Node.Id) == true ? new TestParameter[]{new("omitted",TestValueKind.Text,false)} : [],
                 ..primitive != null ? DeviceExecution.Evidence(primitive) : Array.Empty<TestParameter>(),
                 ..primitive != null && project.Schema >= 6 ? DeviceEvidence.Ports(project.Composition != null) : Array.Empty<TestParameter>(),
                 ..op.Node.Panel != null ? PanelEvidence : Array.Empty<TestParameter>(),
                 ..project.Program!=null ? new TestParameter[]{new("program",TestValueKind.Text,false)} : []],Create);
            if (role != null && selection?.Skipped.Contains(op.Node.Id) != true)
            {
                var binding = project.Composition?.Find(role.Id);
                var required = binding == null ? role.Driver.Interface : new TestContractId("ate.composite." + binding.Model,1);
                registration = registration with
                {
                    RequiredDeviceInterfaces = new Dictionary<string, TestContractId> { [role.Id] = required }
                };
            }
            registry.Register(registration);
            return new TestStepDefinition { Id = $"n{index}", TypeId = type, Title = op.Node.Title,
                Timeout = layout?.Operations[op.Node.Id].Phase==ProgramPhase.Fault
                    ? TimeSpan.FromSeconds(5d / project.Program!.Flow.Fault.Length) :
                    op.Node.Kind == BlockKind.Wait ? timeout : TimeSpan.FromMinutes(observe == null ? 1 : 5) };
        }).ToArray();
        var children = new List<TestStepDefinition>();
        var setup = new List<TestStepDefinition>();
        TestStepDefinition[] cleanup = [];
        for (int i = 0; i < steps.Length;)
        {
            var entry = program[i];
            if (entry.Node.Kind == BlockKind.Cleanup) { cleanup = steps[i..]; break; }
            var target = layout?.Operations[entry.Node.Id].Phase==ProgramPhase.Setup ? setup : children;
            target.Add(steps[i++]);
            if (entry.Node.Kind != BlockKind.Parallel) continue;
            var branches = new List<TestStepDefinition>();
            while (i < entry.Exit)
            {
                int end = program[i].Exit;
                branches.Add(end == i + 1 ? steps[i] : new TestStepDefinition
                    { Id = "branch" + i, Kind = TestNodeKind.Sequence, Children = steps[i..end] });
                i = end;
            }
            target.Add(new() { Id = "parallel" + entry.Index, Kind = TestNodeKind.Parallel, Children = branches });
        }
        List<TestParameter> parameters = [new("project", TestValueKind.Text, Default: TestValue.String(project.Name)),
            new("sourceHash", TestValueKind.Text, Default: TestValue.String(project.Digest()))];
        if (selection?.Local != null)
            parameters.Add(new("localInstruments", TestValueKind.Boolean, Default: TestValue.Bool(true)));
        if (selection is { Partial: true })
        {
            parameters.Add(new("coverage", TestValueKind.Text, Default: TestValue.String(selection.Coverage)));
            parameters.Add(new("omittedItems", TestValueKind.Text, Default: TestValue.String(string.Join(",", selection.Omitted.Keys.Order()))));
        }
        if (program.Any(op => Signals.Statistical(op.Node.Kind)))
            parameters.Add(new("statisticsMethod", TestValueKind.Text, Default: TestValue.String(Signals.StatisticsVersion)));
        if (program.Any(op => op.Node.Kind is BlockKind.CrossingFrequency or BlockKind.DutyCycle))
            parameters.Add(new("timingMethod", TestValueKind.Text, Default: TestValue.String("crossing-30-50-70/1")));
        if (positions != null)
            parameters.Add(new("positionHash", TestValueKind.Text, Default: TestValue.String(
                DataFiles.DataExport.PlanHash(positions))));
        if (packageId != null)
            parameters.Add(new("packageId", TestValueKind.Text, Default: TestValue.String(packageId)));
        if (project.HasPanel && frames.Values.SingleOrDefault()?.Panel is { } simulation)
            parameters.Add(new("panelDigest", TestValueKind.Text, Default: TestValue.String(simulation.Digest)));
        if (debug != null)
        {
            parameters.Add(new("packageId", TestValueKind.Text, Default: TestValue.String(debug.PackageId)));
            parameters.Add(new("debugId", TestValueKind.Text, Default: TestValue.String(debug.DebugId.ToString("N"))));
        }
        if (stationsPlan?.Digest is { } digest)
            parameters.Add(new("stationProfileHash", TestValueKind.Text, Default: TestValue.String(digest)));
        if (project.Inspections is { } inspections)
            parameters.Add(new("inspectionMethod", TestValueKind.Text,
                Default:TestValue.String(inspections.Library(project).Content.Catalog!.Calculation)));
        if (project.Pcs != null)
            parameters.Add(new("pcsMethod", TestValueKind.Text, Default: TestValue.String(PcsReport.Calculation)));
        var plan = registry.Compile(new()
        {
            Id = PlanId, Title = project.Name, Version = version,
            Inputs = parameters.ToArray(),
            RunTimeout = timeout,
            RetainResourcesForRun = project.DeviceRoles != null && project.Program?.Environment.Segmented!=true,
            AllowStepLeases = project.Program?.Environment.Segmented==true,
            CleanupCondition = project.Program == null ? TestCleanupCondition.Automatic : TestCleanupCondition.AfterSetupEntry,
            Setup = new() { Id="setup",Kind=TestNodeKind.Sequence,Children=[..setup] },
            Main = new() { Id = "main", Kind = TestNodeKind.Sequence, Children = children },
            Cleanup = new() { Id = "cleanup", Kind = TestNodeKind.Sequence, Children = cleanup }
        });
        return (registry, plan);
    }

    public static void Check(VisualProject project) => Check(project, default);

    internal static void Check(VisualProject project, CancellationToken token, Action<string,int>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        Build(project, 1, [], null);
        if (project.Composition != null) _ = StationPlan.For(project);
        ExtensionStore.Verify(project);
        project.CheckRecordings(token, progress);
    }

    internal static async Task<BatchResult> Execute(string storage, VisualProject project, StationInput[] inputs,
        CancellationToken token, int version = 0, Action<TestRunResult>? completed = null,
        Func<NodeEvent, CancellationToken, Task>? observe = null, OperatorAdmission? admission = null, Action<NodeEvent>? reading = null,
        Dictionary<string,ExtensionStore.Installed>? approved = null, StationPlan? stationsPlan = null,
        PublishedDebug? debug = null, DeviceExecution? devices = null, Action<string, Guid>? registered = null, string? packageId = null,
        IPanelSession? preparedPanel = null, EnvironmentOwner? environment=null, ExecutionSelection? selection = null)
    {
        selection?.Validate(project);
        if (admission == null && debug == null) token.ThrowIfCancellationRequested();
        var stations = inputs.ToArray();
        using var capacity = admission == null && debug == null && version == 0
            ? DataFiles.StorageBudget.Original(storage,stations.Length,token) : null;
        if (project.DeviceRoles != null)
        {
            project = System.Text.Json.JsonSerializer.Deserialize<VisualProject>(project.Bytes(), VisualProject.Json)!;
            if (devices == null) Check(project, token);
        }
        if (project.Inspections != null)
        {
            project.Operation.ValidateSerials(stations);
            if (project.RequiredSerial != "" && stations[0].Serial != project.RequiredSerial)
                throw new InvalidDataException("序列号与检测记录不一致");
        }
        var id = debug?.Batch ?? admission?.Batch ?? Guid.NewGuid();
        using var extensions = new ExtensionExecution(approved ?? ExtensionStore.Verify(project));
        stationsPlan ??= StationPlan.For(project);
        await using var panel = preparedPanel ?? GuiAutomationHost.Current.PreparePanel(project, stationsPlan, stations);
        var required = selection is { Partial:true } ? selection.ActiveRoles : null;
        using var reservation = devices == null && project.Program==null ? new BenchReservation(stationsPlan, stations, roles:required) : null;
        using var local=project.Program!=null && environment==null ? new EnvironmentOwner() : null;
        var owner=environment??local;
        var layout=project.Program?.Expand();
        await using var equipment = devices ?? (project.DeviceRoles == null ? null : DeviceExecution.Prepare(project, stationsPlan, stations, selection));
        string folder = Path.Combine(storage, id.ToString("N"));
        project.Save(Path.Combine(folder, "source.atevis"));
        stationsPlan.Save(folder);
        admission?.Save(folder);
        using var execution = owner?.Enter(storage,project,stationsPlan,required,transient:environment == null);
        var session = execution?.Session;
        if(session==null) ResourceIntent.CheckAvailable(storage,stationsPlan.Ports(stations,required).Select(p=>p.Resource));
        else session.CheckExtensions(stations,required);
        if (equipment != null) await equipment.OpenAsync(token,project.Program?.Environment.Segmented==true ? session : null);
        var frames = stations.ToDictionary(s => s.Id, s => new Frame(project, s, id, extensions)
            { Plan = stationsPlan, Devices = equipment, Panel = panel, Selection = selection, Stop = token });
        var positions = new List<DataFiles.PlannedStep>();
        var (registry, plan) = Build(project, Math.Max(version, 1), frames, observe, reading, stationsPlan, debug, equipment, packageId, positions, selection);
        DataFiles.DataExport.PreservePlan(folder,positions);
        TestRunResult[] runs;
        await using (var data = new TestDataStore(Path.Combine(folder, "data")) { UseWindowsWriteThrough = true })
        {
            await using var host = new TestEngineHost(registry, data, stationsPlan.Options);
            if (panel != null) host.RegisterScreenshotProvider(IPanelSession.Provider, panel);
            if (equipment != null) await equipment.ConnectAsync(host, token, stations);
            foreach (var s in stations) host.ConfigureStation(new(s.Id, equipment?.Station(s.Id) ?? []));
            runs = await Task.WhenAll(stations.Select(async s =>
            {
                var options = new TestRunOptions(CampaignId: id, Purpose: version == 0 || debug != null ? TestRunPurpose.LiveDebug : selection?.Purpose ?? TestRunPurpose.Simulation,
                    Report: new("visual", 1, project.Name), ReportDirectory: Path.Combine(folder, "reports", s.Id), ReportRequired: true);
                var frame=frames[s.Id];
                if(session!=null) frame.Values=new(project.Program!,layout!,s,stationsPlan,session,frame.Numbers,token,equipment,selection);
                TestRunResult? run=null;
                try
                {
                    run = await frame.Submission.Run(host,s,plan,options,frame.Values?.Token??token,(station, runId) =>
                    {
                        registered?.Invoke(station, runId);
                        stationsPlan.Submitted?.Invoke(station, runId);
                        panel?.Bind(runId);
                    });
                }
                finally { if(frame.Values!=null) await frame.Values.Finish(run); }
                run = await RunData.FinishReportAsync(data, run, options.ReportDirectory!);
                completed?.Invoke(run);
                return run;
            }));
        }
        bool failed = false;
        if (project.Template is { } template)
        {
            var archive = new RunArchive(storage);
            foreach (var run in runs.Where(r => r.State == TestRunState.Completed && r.EvidenceComplete))
            {
                var key = new RunKey(id, run.StationRunId);
                try
                {
                    var report = HistoryReport.Build(template, key, await archive.ReadLockedAsync(key));
                    var path = Path.Combine(folder, "reports", run.StationId, "summary.html");
                    ReportTemplate.WriteNew(path, System.Text.Encoding.UTF8.GetBytes(report.Html()));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    failed = true;
                }
            }
        }
        return new(id, folder, runs, new Dictionary<string, Trace>()) { TemplateFailed = failed, Positions = [..positions] };
    }

    private static readonly TestParameter[] PanelEvidence =
    [
        new("panelAction", TestValueKind.Text), new("panelTarget", TestValueKind.Text),
        new("panelControl", TestValueKind.Text), new("panelDigest", TestValueKind.Text),
        new("panelInput", TestValueKind.Number, false), new("screenshot", TestValueKind.Artifact, false)
    ];
}
