using Ate;
using Ate.Scripts;
using SimpleSharp.TestEngine;

internal static class PlatformChecks
{
    private static void Require(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
    }

    public static async Task RunAsync(string storage)
    {
        var project = ScriptProject.Laboratory(LabPlan.Demo());
        var points = new List<ScriptPause>();
        var point = new DebugPoint("driver.js", 5, (pause, _) =>
        {
            points.Add(pause);
            return Task.FromResult(points.Count == 1);
        });
        var debug = await Task.Run(() => ScriptBench.RunAsync(storage, project, "A", "DEBUG", debug: point));
        Require(debug.Result.Verdict == TestVerdict.Pass && points.Count >= 2 &&
            points[0].Variables.Contains("amps") && points[1].Line != 5,
            "debug: " + points.Count + " " + points.FirstOrDefault() + string.Join(" ", debug.Result.Errors));
        // Hold the evaluator after a shared meter read. Another station must still be able to read.
        var meter = project with { Flow = "function* flow(){yield test('V','meter.read',0,'identity','V',4,6);}" };
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancellationTokenSource();
        var paused = Task.Run(() => ScriptBench.RunAsync(storage, meter, "B", "PAUSE", cancel.Token,
            debug: new("items.js", 3, (_,t) => { reached.SetResult(); return Wait(t); })));
        static async Task<bool> Wait(CancellationToken t) { await Task.Delay(-1, t); return false; }
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(8));
        ScriptRun independent;
        try { independent = await ScriptBench.RunAsync(storage, project, "C", "OTHER").WaitAsync(TimeSpan.FromSeconds(6)); }
        finally { cancel.Cancel(); }
        try { var stopped = await paused.WaitAsync(TimeSpan.FromSeconds(5)); Require(stopped.Result.State == TestRunState.Cancelled,"cancel"); }
        catch (OperationCanceledException) {}
        Require(independent.Result.Verdict == TestVerdict.Pass, "station isolation");

        using (var lease = await VirtualLease.EnterAsync("shared", default))
        {
            using var timeout = new CancellationTokenSource(50);
            try { using var other = await VirtualLease.EnterAsync("shared", timeout.Token); throw new Exception("overlap"); }
            catch (OperationCanceledException) {}
        }
        using (var worker = new ScriptWorker(project, "A", "EXIT", default, null))
        {
            using var child = System.Diagnostics.Process.GetProcessById(worker.ProcessId);
            child.Kill();
            await child.WaitForExitAsync();
            try { worker.Ask(new("advance"), default); throw new Exception("worker exit undetected"); }
            catch (InvalidDataException e) { Require(e.Message.Contains("脚本进程"), e.Message); }
        }
        var config = LabPlan.Demo();
        var fault = project with { Lab = (config with { UnseatedStation = "B" }).Text() };
        var blocked = await ScriptBench.RunAsync(storage, fault, "B", "FIXTURE");
        Require(blocked.Result.State == TestRunState.Error &&
            ScriptBench.Describe(blocked.Result).Any(s => s.Contains("Fixture not seated")), "fixture check");
        var connector = config.Routes.Select(r => r.Role == "meter" ? r with { Channel = "IN" } : r).ToArray();
        var rerouted = project with { Lab = (config with { Routes = connector }).Text(),
            Flow = "function* flow(){yield* recipe('setup'); yield* recipe('main'); yield* recipe('cleanup');}" };
        var input = await ScriptBench.RunAsync(storage, rerouted, "D", "REROUTE");
        Require(input.Result.Steps.Count == 4 && input.Result.Steps[1].Outputs["value"].Number == 5 &&
            input.Result.Steps[1].Outputs["channel"].Text == "IN", "routing and subflows");
        foreach (var invalid in new[] {
            config with { Routes = [config.Routes[0], config.Routes[0]] },
            config with { Library = [] }, config with { Products = [new("Bad", 1, 1, new() { ["unknown"] = new(0,1) })] },
            config with { Sequence = [new("加载", 5, 0, 5)] },
            config with { Routes = [..config.Routes, new("bad", "absent", "X", "R", "V")] } })
        {
            try { ScriptBench.Check(project with { Lab = invalid.Text() }, "A", "INVALID", default);
                throw new Exception("accepted invalid lab configuration"); }
            catch (InvalidDataException) { }
        }
        var archive = new RunArchive(storage);
        foreach (int volts in new[] {5,12})
        {
            var lab = LabPlan.Demo(rack: "Rack" + volts).ApplyProduct("DC" + volts);
            var name = lab.Product;
            string folder = Path.Combine(storage, "projects", name);
            ScriptProject.Empty().Create(folder);
            var source = ScriptProject.Laboratory(lab);
            source.Save(folder, ScriptProject.Empty());
            Require(ScriptProject.Read(folder) == source, "workspace");
            var release = ScriptRelease.Publish(storage, name, 0, source, default);
            var first = new List<TestRunResult>();
            await using (var line = new ScriptLine(storage, release, true))
            {
                for (int round = 0; round < 2; round++)
                {
                    var results = await Task.WhenAll(new[] { "A","B","C","D" }.Select(id =>
                        line.Start(id, $"{name}-{round}-{id}", false)));
                    foreach (var run in results)
                    {
                        line.Retire(run.StationId);
                        Require(run.EvidenceComplete && run.State == TestRunState.Completed && run.Steps.Count == 4 &&
                            run.Verdict == (run.StationId == "D" ? TestVerdict.Fail : TestVerdict.Pass),
                            name + " " + string.Join(" ", run.Errors));
                        Require(run.Steps[1].Outputs["resource"].Text == "Rack" + volts + "-DMM", "binding");
                        first.Add(run);
                    }
                }
                var repeat = await line.Start("A", name + "-0-A", true);
                line.Retire("A");
                Require(repeat.RetestGroupId == first[0].RetestGroupId && repeat.RetestGroupId != null, "retest");
            }
            var edited = source with { Lab = (lab with { FaultStation = "" }).Text() };
            await using (var line = new ScriptLine(storage, release, true))
            {
                ScriptRelease.Publish(storage, name, 1, edited, default);
                try { _ = line.Start("A", "STALE", false); throw new Exception("stale version admitted"); }
                catch (InvalidOperationException) { }
            }
            var restored = ScriptRelease.Publish(storage, name, 2, ScriptRelease.At(storage, name, 1).Source, default);
            Require(restored.Version == 3 && restored.Digest == release.Digest, "rollback");
            var rows = (await archive.SearchAsync(name + "-")).Rows;
            Require(rows.Length == 9 && QualitySummary.From(rows) is { Passed: 7, Failed: 2, Review: 0, First: 8 }, "quality");
            foreach (var row in rows)
            {
                var entry = await archive.ReadAsync(row.Key);
                Require(entry.Run.PlanVersion == 1 && entry.Trace?.Samples.Length == 128 && entry.ReportVerified &&
                    Math.Abs(entry.Trace.Samples.Average() - (volts - lab.Resistance - (row.Station == "D" ? .15 : 0))) < 1e-9, "archived wave");
            }
            Console.WriteLine($"{name}: 8 serials + retest, 7 pass / 2 fail, waveforms and v1 to v3 rollback verified");
        }
    }
}
