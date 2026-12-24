using SimpleSharp.TestEngine;

namespace Ate.Scripts;

public sealed record ScriptRun(RunKey Key, TestRunResult Result, string Directory);

public static class ScriptBench
{
    // A station runs one step at a time. The first step supplies its own
    // deadline to the handshake, then the device reuses that same worker.
    private sealed class StationScript(Func<CancellationToken, ScriptSequence> start) : IDisposable
    {
        private ScriptSequence? _sequence;
        public ScriptSequence Open(CancellationToken token) => _sequence ??= start(token);
        public ScriptSequence Active => _sequence ?? throw new InvalidOperationException("脚本工位尚未启动。");
        public void Dispose() => _sequence?.Dispose();
    }

    public static void Check(ScriptProject project, string station, string serial, CancellationToken token)
    {
        project.CheckSize();
        if (project.CSharp) throw new InvalidOperationException("请在 Studio 中编译 C# 工程。");
        using var sequence = new ScriptSequence(project, station, serial, token);
        ScriptSequence.Prepare(new TestRegistry(), project.Digest(), (_, _) => sequence);
    }

    public static async Task<ScriptRun> RunAsync(string storage, ScriptProject project, string station,
        string serial, CancellationToken token = default, string projectName = "draft", DebugPoint? debug = null,
        Action<int>? stepStarted = null)
    {
        if (!StationProfile.ValidId(station) || string.IsNullOrWhiteSpace(serial) ||
            serial.Length > 48 || serial.Any(char.IsControl))
            throw new ArgumentException("无效工位或序列号。");
        var batch = await DataFiles.DataExport.Finish(ExecuteAsync(storage, project, [new(station, serial)], null, token, _ => {}, ScriptRelease.ValidName(projectName), debug, stepStarted: stepStarted));
        var result = batch.Results.Single();
        return new(new(batch.Id, result.StationRunId), result, batch.Directory);
    }

    public static Task<BatchResult> BatchAsync(string storage, ScriptRelease release, StationInput[] inputs,
        CancellationToken token, Action<TestRunResult> completed)
    {
        RunData.Validate(inputs);
        if (ScriptRelease.Latest(storage, release.Name) != release)
            throw new InvalidOperationException("脚本发布版本已变化，请重新选择。");
        return DataFiles.DataExport.Finish(ExecuteAsync(storage, release.Source, inputs, release, token, completed, release.Name));
    }

    internal static async Task<ScriptRun> RunManagedAsync(string storage, ScriptProject project, ManagedImage image,
        string station, string serial, CancellationToken token, string name, DebugPoint? debug = null, Action<int>? pointer = null)
    {
        if (!StationProfile.ValidId(station)) throw new ArgumentException("无效工位。");
        StationInput[] inputs = [new(station, serial)];
        RunData.ValidateSerials(inputs, "");
        var batch = await DataFiles.DataExport.Finish(ExecuteAsync(storage, project, inputs, null, token, _ => {},
            ScriptRelease.ValidName(name), debug, stepStarted: pointer, compiled: image));
        var result = batch.Results.Single();
        return new(new(batch.Id, result.StationRunId), result, batch.Directory);
    }

    internal static async Task<BatchResult> ExecuteAsync(string storage, ScriptProject project, StationInput[] inputs,
        ScriptRelease? release, CancellationToken token, Action<TestRunResult> completed, string projectName, DebugPoint? debug = null, Guid? group = null, Guid? campaign = null,
        Action<int>? stepStarted = null, OperatorAdmission? admission = null, StationPlan? stationsPlan = null,
        Action<string, Guid>? registered = null, ManagedImage? compiled = null, string? packageId = null)
    {
        if (admission == null) token.ThrowIfCancellationRequested();
        project.CheckSize();
        var managed = release?.Managed ?? compiled;
        if (project.CSharp != (managed != null) || managed != null && managed.SourceHash != project.Digest())
            throw new InvalidDataException("缺少与本次 C# 源码匹配的编译输出。");
        if (managed != null && debug == null) managed.Verify(project);
        var lab = managed == null ? null : LabPlan.Parse(project.Lab!);
        using var capacity = admission == null && stationsPlan == null
            ? DataFiles.StorageBudget.Original(storage,inputs.Length,token) : null;
        using var reservation = stationsPlan == null
            ? new BenchReservation(project.DevicePlan(), inputs.Select(s => s.Id), manual: false)
            : new BenchReservation(stationsPlan, inputs);
        reservation.CheckAvailable(storage);
        var submissions = inputs.ToDictionary(input => input.Id, _ => new StationSubmission());
        // A cancelled admission must not start a script worker.
        var sequences = inputs.ToDictionary(s => s.Id, s => new StationScript(startToken =>
            new(project, s.Id, s.Serial, startToken, debug, stationsPlan) { StepStarted = stepStarted }));
        var sessions = managed == null ? null : inputs.ToDictionary(s => s.Id, s =>
            new Lazy<ManagedSequence>(() => new(managed, lab!, s, debug, stationsPlan, stepStarted)));
        try
        {
            if (managed == null && admission == null && stationsPlan?.Digest == null)
                foreach (var seq in sequences.Values) seq.Open(token);
            var registry = new TestRegistry();
            var plan = managed == null
                ? ScriptSequence.Prepare(registry, project.Digest(), (id, stepToken) => sequences[id].Open(stepToken), projectName, release?.Version ?? 1, debug != null, stationsPlan?.Digest)
                : ScriptSequence.PreparePlan(registry, project.Digest(), () => new ManagedSequence.Step(id => sessions![id].Value),
                    projectName, release?.Version ?? 1, debug != null, stationsPlan?.Digest,
                    ManagedContract.Hash(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(managed)), packageId);
            var batch = admission?.Batch ?? Guid.NewGuid();
            string folder = Path.Combine(storage, batch.ToString("N"));
            project.Create(Path.Combine(folder, "source"));
            stationsPlan?.Save(folder);
            admission?.Save(folder);
            await using var data = new TestDataStore(Path.Combine(folder, "data")) { UseWindowsWriteThrough = true };
            await using var host = new TestEngineHost(registry, data, stationsPlan?.Options);
            foreach (var input in inputs)
            {
                if (managed != null)
                {
                    await ManagedRack.ConnectAsync(host, input.Id, lab!, admission == null ? token : default);
                    continue;
                }
                string id = "virtual-" + input.Id;
                host.Devices.RegisterProvider(id, 1, () => new ScriptDevice(() => sequences[input.Id].Active, input.Id));
                host.Devices.Add(new(id, id, 1, new Dictionary<string, TestValue>(), "SIMULATED:js-" + input.Id));
                host.ConfigureStation(new(input.Id, [new("bench", id)]));
                await host.Devices.ConnectAsync(id, admission == null ? token : default);
            }
            if (host.Devices.Snapshot().Any(d => d.Identity?.Simulation != true))
                throw new InvalidDataException("仿真身份缺失。");
            var results = await Task.WhenAll(inputs.Select(async input =>
            {
                var options = new TestRunOptions(CampaignId: campaign ?? batch, RetestGroupId: group,
                    Purpose: release == null ? TestRunPurpose.LiveDebug : TestRunPurpose.Simulation,
                    Report: new(managed == null ? "js" : "csharp", 1, (managed == null ? "脚本工程 / " : "C# 仿真 / ") + (release?.Name ?? "仿真调试")),
                    ReportDirectory: Path.Combine(folder, "reports", input.Id), ReportRequired: true);
                var run = await submissions[input.Id].Run(host,input,plan,options,token,(station,id) =>
                {
                    registered?.Invoke(station,id);
                    stationsPlan?.Submitted?.Invoke(station,id);
                });
                sequences[input.Id].Dispose();
                if (sessions?[input.Id].IsValueCreated == true) await sessions[input.Id].Value.DisposeAsync();
                run = await RunData.FinishReportAsync(data, run, options.ReportDirectory!);
                completed(run);
                return run;
            }));
            var traces = new Dictionary<string, Trace>();
            foreach (var result in results)
                if (RunData.ReadTrace(data, result) is { } trace) traces.Add(result.StationId, trace);
            return new(batch, folder, results, traces);
        }
        finally
        {
            foreach (var seq in sequences.Values) seq.Dispose();
            if (sessions != null)
                foreach (var session in sessions.Values) if (session.IsValueCreated) await session.Value.DisposeAsync();
        }
    }

    public static Visual.VisualProject? VerifySource(string folder, TestRunResult run)
    {
        if (run.PlanId == Visual.VisualRun.PlanId)
        {
            var source = Visual.VisualProject.Read(Path.Combine(folder, "source.atevis"));
            if (source.Digest() != run.Inputs["sourceHash"].Text) throw new InvalidDataException("可视化快照摘要不一致");
            var profile = StationPlan.Verify(folder, run, source.Schema >= 6);
            if (source.Schema >= 6) Devices.DeviceEvidence.Verify(source, profile, run);
            return source;
        }
        StationPlan.Verify(folder, run);
        if (run.PlanId == "script-bench" && ScriptProject.Read(Path.Combine(folder, "source")).Digest() !=
            run.Inputs.GetValueOrDefault("sourceHash")?.Text)
            throw new InvalidDataException("脚本快照摘要不一致。");
        return null;
    }

    public static MeasurementResult[] Measurements(TestRunResult run) => run.Steps
        .Where(s => s.Outputs.ContainsKey("label"))
        .Select(s => new MeasurementResult(s.Outputs["label"].Text!, s.Outputs["unit"].Text!,
            s.Outputs["value"].Number, s.Outputs["low"].Number, s.Outputs["high"].Number, Components.ComponentLine.ScalarVerdict(s.Outputs,s.Verdict))).ToArray();

    internal sealed record Reading(string Path, string Label, string Unit, double Value, double? Low, double? High, TestVerdict Verdict);

    internal static Reading? ReadStep(string plan, TestStepResult step)
    {
        var v = step.Outputs;
        if (v.TryGetValue("label", out var label))
            return new(step.Invocation.StepPath, label.Text!, v["unit"].Text!, v["value"].Number,
                v["low"].Number, v["high"].Number, Components.ComponentLine.ScalarVerdict(v,step.Verdict));
        if (plan == Visual.VisualRun.PlanId && v.TryGetValue("record", out var record))
            return new(step.Invocation.StepPath, record.Text!, v["unit"].Text!, v["value"].Number,
                null, null, TestVerdict.NotEvaluated);
        return null;
    }

    internal static IEnumerable<Reading> Readings(TestRunResult run) =>
        run.Steps.Select(step => ReadStep(run.PlanId,step)).OfType<Reading>();

    public static VerdictRow[] Rows(TestRunResult run) => ResultRows(run).Select(entry => entry.Row)
        .OrderByDescending(r => r.Verdict == TestVerdict.Fail).ToArray();

    // Keep each scalar attached to its original scan point until the caller
    // finishes its projection. Repeated labels are not unique identifiers.
    internal static IEnumerable<(VerdictRow Row, TestStepResult? Scalar)> ResultRows(TestRunResult run)
    {
        foreach (var step in run.Steps)
            if (ReadStep(run.PlanId, step) is { } r)
                yield return (new(r.Verdict, r.Label, EngineeringText.Format(r.Value, r.Unit, 7),
                    r.Low is double low && r.High is double high ? EngineeringText.Limits(low, high, r.Unit) : "仅记录"), step);
        foreach (var f in run.Steps.SelectMany(s => Components.ComponentLine.Read(s.Outputs)))
            yield return (new(f.Verdict, f.Name, f.Reading, f.Rule), null);
        foreach (var f in run.Steps.SelectMany(s => Visual.PcsFinding.Read(s.Outputs)))
            yield return (new(f.Verdict, f.Name, f.Reading, f.Rule), null);
    }

    public static IEnumerable<string> Describe(TestRunResult run)
    {
        if (run.PlanId is not ("script-bench" or Visual.VisualRun.PlanId)) yield break;
        string version = run.Purpose == TestRunPurpose.LiveDebug ? "草稿" : $"v{run.PlanVersion}";
        yield return $"{run.Inputs.GetValueOrDefault("project")?.Text}    {version}    {run.StationId}    {run.DutId}    {run.State}    {run.Verdict}";
        int index = 0;
        foreach (var step in run.Steps)
        {
            var v = step.Outputs;
            if (v.TryGetValue("label", out var label))
                yield return $"{++index:00}   {(Components.ComponentLine.ScalarVerdict(v,step.Verdict) == TestVerdict.Pass ? "合格" : "超限")}   {label.Text}   " +
                    $"{v["value"].Number:G7} {v["unit"].Text}    [{v["low"].Number:G}, {v["high"].Number:G}]" +
                    (v.TryGetValue("resource", out var resource)
                        ? $"\n      {resource.Text} / {v["channel"].Text}" +
                          (v.TryGetValue("signal", out var signal) ? $" → {signal.Text}" : "") +
                          $"    等待 {v["waitMs"].Number:F2} ms" : "");
            else if (v.TryGetValue("record", out var record))
                yield return $"{++index:00}   仅记录   {record.Text}   {v["value"].Number:G7} {v["unit"].Text}";
            else if (v.ContainsKey("findings"))
                foreach (var f in Visual.PcsFinding.Read(v))
                    yield return $"{++index:00}   {f.Status}   {f.Name}   {f.Reading}    {f.Rule}";
            else if (v.TryGetValue("driver", out var driver))
                yield return $"{v["title"].Text}    {v["resource"].Text} / {v["transport"].Text!.ToUpperInvariant()}    {driver.Text}";
            else if (v.TryGetValue("resource", out var instrument) && v.TryGetValue("channel", out var port))
                yield return $"{v.GetValueOrDefault("title")?.Text}    {instrument.Text} / {port.Text}    等待 {v["waitMs"].Number:F2} ms";
            else if (!v.ContainsKey("observations") && !v.ContainsKey("basis")) yield return $"{step.State}    {string.Join(" ", step.Diagnostics)}";
            foreach (var line in Components.ComponentLine.Read(v))
                yield return $"{++index:00}   {line.Status}   {line.Name}   {line.Reading}    {line.Rule}";
        }
        foreach (string error in run.Errors) yield return error;
        if (run.Inputs.TryGetValue("sourceHash", out var hash)) yield return "工程摘要    " + hash.Text?[..12];
    }
}
