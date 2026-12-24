using Ate;
using Ate.DataFiles;
using Ate.Devices;
using Ate.Desktop;
using Ate.Outputs;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static class InstrumentProjectChecks
{
    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }

    internal static async Task Run(string root, string output, string[] args)
    {
        Dependencies();
        var project = SignalExample.Create();
        VisualRun.Check(project);
        if (args is ["--instrument-project","--recorded",var recordings])
        {
            await Recorded(project, root, recordings);
            return;
        }
        Check(project.Schema == 10, "signal reader");
        var directory = Directory.CreateDirectory(args.Contains("--save-example") ?
            Path.Combine(output, "signal-project") : Path.Combine(root,"signal")).FullName;
        string file = Path.Combine(directory, project.Name + ".atevis");
        project.Save(file, false);
        var stations = new StationProfile(["A"], StationMode.Batch, 1, []);
        stations.Save(Path.Combine(directory, "single.atestations"));
        using var package = RunPackage.Open(RunPackage.Publish(directory, project)).WithStations(stations);
        var requirements = new TestRequirements(VisualProject.Read(file));
        var problems = requirements.Devices.Single(d => d.Role.Id == "afg").Steps.ToDictionary(b => b.Id,b => "缺少信号源");
        var items = requirements.Assess(problems);
        Check(items is [{ Ready:true }, { Ready:false }, { Ready:false }, { Ready:false }], "partial availability");
        try { requirements.Select(null, problems); throw new Exception("full accepted"); }
        catch(InvalidDataException error) when (error.Message.Contains("信号源")) { }
        var storage = Path.Combine(root,"runs");
        StationInput[] inputs = [new("A","DIRECT")];
        var partial = requirements.Select(["g0"], problems);
        using (var reserved = new Ate.Scripts.BenchReservation(package.Stations, inputs, true, new HashSet<string>{"afg"}))
        {
            var scoped = await package.RunSelectedAsync(storage,inputs,default,null,null,null,null,partial);
            Check(scoped.Results.Single().Verdict == TestVerdict.Indeterminate &&
                package.Resources.Length == 1 && scoped.DataFile?.Saved == true, "unused generator was reserved");
        }
        var full = await package.RunAsync(storage, inputs, default);
        var run = full.Results.Single();
        Check(run.State == TestRunState.Completed && run.Verdict == TestVerdict.Pass && run.EvidenceComplete &&
            run.Simulation && run.Steps.Count(s => s.Verdict == TestVerdict.Pass) == 30 && full.DataFile?.Saved == true,
            $"{run.State} {run.Verdict} {string.Join(", ",run.Errors)} {full.DataFile?.Message}");
        var record = await new RunArchive(storage).ReadAsync(new(full.Id, run.StationRunId));
        Check(record.IntegrityVerified && record.Traces.Length == 8, "missing or invalid captured traces");
        _ = VisualOutputs.History(record);
        package.Dispose(); // Release the full-program environment before opening a Studio session.
        var batch = await VisualRun.Execute(storage, project, inputs, default, selection:partial);
        var result = batch.Results.Single();
        Check(result.State == TestRunState.Completed && result.EvidenceComplete && result.Verdict == TestVerdict.Indeterminate &&
            result.Inputs["coverage"].Text == "1/4" && result.Steps.Count(s=>s.Outputs.ContainsKey("omitted")) == 3 &&
            result.Operations!.All(o => o.Binding?.Role != "afg"), $"partial {result.State} {result.Verdict} {string.Join(",",result.Errors)}");
        record = await new RunArchive(storage).ReadAsync(new(batch.Id,result.StationRunId));
        Check(record.IntegrityVerified && record.Traces.Length == 2,"partial history");
        var report = HistoryReport.Build(ReportTemplate.Default, new(batch.Id,result.StationRunId), record);
        Check(report.Result.Contains("1/4") && report.Html().Contains("缺少信号源") &&
            report.Pages.SelectMany(x => x).Count(line => line.Verdict == "未执行") == 3, "partial report");
        _ = VisualOutputs.History(record);
        await Local(project,storage,inputs);
        Console.WriteLine("Program roundtrip, full simulation, eight traces and scope-only partial run passed.");
    }

    private static void Dependencies()
    {
        var program = new TestProgram(TestEnvironment.Empty, new("依赖检查",
            [new(new("ready", BlockKind.Constant, "准备", Value:1))],
            [
                new(new("first", BlockKind.Group, "测量")),
                new(new("read", BlockKind.Constant, "采样", "first", Value:7)),
                new(new("second", BlockKind.Group, "使用测量")),
                new(new("compute", BlockKind.Constant, "计算", "second"), "N.read + 1"),
                new(new("third", BlockKind.Group, "独立步骤")),
                new(new("other", BlockKind.Constant, "常数", "third", Value:2))
            ], [], []), []);
        var project = program.Apply(new VisualProject("Dependencies", []));
        var checks = new TestRequirements(project);
        var problems = new Dictionary<string,string>();
        var selected = checks.Select(["second"],problems);
        Check(selected.Coverage == "2/3" && selected.Omitted.ContainsKey("third") &&
            !selected.Skipped.Contains("read") && !selected.Skipped.Contains("ready"),"upstream closure");
        problems["read"] = "缺少采样设备";
        Check(checks.Assess(problems) is [{ Ready:false },{ Ready:false },{ Ready:true }],"blocked dependent");
        problems["ready"] = "准备失败";
        Check(checks.Assess(problems).All(i => !i.Ready),"mandatory preparation");
        foreach (var requested in new string[][] { [], ["missing"], ["third"] })
        {
            try { checks.Select(requested, problems); throw new Exception("admitted bad subset"); }
            catch (InvalidDataException) { }
        }
        try { selected.Validate(project with { TimeoutMinutes = 11 }); throw new Exception("stale selection"); }
        catch (InvalidDataException) { }
    }

    internal static FyDirectChecks.Generator Generator() => new()
    {
        Fields = { ["FF"] = "00015000.000000", ["FD"] = "50000" }, StaleAt = 3
    };

    // Replay the original bench recordings through both protocol fixtures. AFG2 retained
    // 15% duty, so the 50% example must catch the CH4 duty and DC failures in groups 1 and 3.
    private static async Task Recorded(VisualProject project, string root, string directory)
    {
        var gen = new FyDirectChecks.Generator { Recorded = directory, StaleAt = -1 };
        var initial = gen.Fields.ToArray();
        await using var scope = gen.Scope();
        var checks = new TestRequirements(project);
        var local = await LocalInstruments.InspectAsync(gen.Profile(),new("127.0.0.1",scope.Port),default);
        var selection = checks.Select(null,local.Problems(project,checks),local);
        var batch = await DataExport.Finish(VisualRun.Execute(root,project,[new("A","RECORDED")],default,selection:selection));
        var run = batch.Results.Single();
        var failures = run.Steps.Where(s=>s.Verdict == TestVerdict.Fail)
            .Select(s=>s.Outputs.GetValueOrDefault("label")?.Text).ToArray();
        Check(run.State == TestRunState.Completed && run.EvidenceComplete && run.Verdict == TestVerdict.Fail &&
            failures.Length == 4 && failures.All(label => label is "CH4 正占空比判定" or "CH4 平均值判定") &&
            gen.Fields.SequenceEqual(initial), $"{run.State}, failures {string.Join(",",failures)}, {string.Join(",",run.Errors)}");
        var key = new RunKey(batch.Id,run.StationRunId);
        var archived = await new RunArchive(root).ReadAsync(key);
        Check(archived.IntegrityVerified && archived.Traces.Length == 8 &&
            archived.Traces.All(t => t.Samples.Length == 1000000), "raw traces");
        _ = VisualOutputs.History(archived);
        Check(batch.DataFile is { Saved:true },batch.DataFile?.Message ?? "data missing");
        using var data = new PortableData(batch.DataFile!.File!);
        data.Verify(default);
        var station = data.Stations.Single();
        var waveforms = station.Series.Where(s=>s.Count == 1000000).ToArray();
        Check(waveforms.Length == 8 && station.Origin == "本机实测" && station.Summary.Verdict == TestVerdict.Fail, "portable archive");
        foreach (var series in waveforms)
        {
            var points = data.Load(series);
            Check(archived.Traces.Any(t => t.Samples[0] == points[0] && t.Samples[^1] == points[points.Count-1]),
                "sample endpoints");
        }
        Console.WriteLine("Recorded WFM loopback passed. 8 x 1M samples, 4 expected CH4 failures, settings restored, history and standalone data verified.");
    }

    private static async Task Local(VisualProject project, string storage, StationInput[] inputs)
    {
        var gen = Generator();
        var expected = gen.Fields.ToArray();
        await using var scope = gen.Scope();
        var checks = new TestRequirements(project);
        var recorder = new Ate.Instruments.Zus.ZusScope("127.0.0.1",scope.Port);
        var capture = await LocalInstruments.InspectAsync(null, recorder, default);
        var selection = checks.Select(["g0"],capture.Problems(project,checks),capture);
        var batch = await VisualRun.Execute(storage,project,inputs,default,selection:selection);
        var run = batch.Results.Single();
        Check(!run.Simulation && run.State == TestRunState.Completed && run.Verdict == TestVerdict.Indeterminate &&
            run.Operations!.Count == 2 && gen.Writes == 0, "physical role subset " + string.Join(",",run.Errors));
        var status = new List<string>();
        var target = await LocalInstruments.InspectAsync(gen.Profile(),recorder,default);
        target.Notify = status.Add;
        var role = checks.Devices.Single(d => d.Role.Id == "scope").Role;
        try { target.CheckRoles([role, role with { Id = "extra" }]); throw new Exception("duplicate role accepted"); }
        catch (InvalidDataException e) when (e.Message.Contains("多个角色")) { }
        selection = checks.Select(null,target.Problems(project,checks),target);
        bool paused = false;
        Task Observe(NodeEvent e,CancellationToken token)
        {
            if (e.Before && e.Block.Device == "afg" && !paused)
            {
                Check(gen.Writes == 0,"write before operator admitted the device step");
                paused = true;
            }
            return Task.CompletedTask;
        }
        batch = await VisualRun.Execute(storage,project,inputs,default,observe:Observe,selection:selection);
        run = batch.Results.Single();
        Check(paused && !run.Simulation && run.State == TestRunState.Completed && run.Verdict == TestVerdict.Pass &&
            gen.Writes == 40 && !gen.Unsafe && gen.Fields.SequenceEqual(expected) && status.Last().Contains("恢复"),
            $"live fixture {run.State} {run.Verdict} / {gen.Writes} / {string.Join(",",status)} / {string.Join(",",run.Errors)}");
        var history = await new RunArchive(storage).ReadAsync(new(batch.Id,run.StationRunId));
        Check(history.IntegrityVerified && history.Traces.Length == 8 && !history.Run.Simulation,"local history");
        var report = HistoryReport.Build(ReportTemplate.Default,new(batch.Id,run.StationRunId),history);
        Check(report.Html().Contains("本机实测") && !report.Html().Contains("仿真") &&
            report.Pages.SelectMany(page => page).Count(r => r.Verdict == "合格") == 30,"local report labeling");
        using var stop = new CancellationTokenSource();
        status.Clear();
        batch = await VisualRun.Execute(storage, project, inputs, stop.Token, selection:selection, observe:(e,_) =>
        {
            if (!e.Before && e.Block.Device == "afg") stop.Cancel();
            return Task.CompletedTask;
        });
        Check(batch.Results.Single().State != TestRunState.Completed && gen.Fields["MN"] == "0" && gen.Fields["FN"] == "0" &&
            status.Any(s => s.Contains("关闭")), "cancel must switch off both outputs: " + string.Join(",",status));
        Console.WriteLine("Typed local adapters exercised on virtual UART and loopback scope. Normal restoration and cancel verified.");
    }
}
