using Ate;
using Ate.Scripts;
using SimpleSharp.TestEngine;

internal static class ScriptChecks
{
    public static async Task RunAsync(string storage)
    {
        var project = Templates.Example();
        var folder = Path.Combine(storage, "project");
        project.Create(folder);
        var original = ScriptProject.Read(folder);
        if (original != project) throw new Exception("source roundtrip");
        ScriptBench.Check(project, "A", "SCRIPT-A", default);
        var pair = await Task.WhenAll(new[] { "A", "D" }.Select(id =>
            ScriptBench.RunAsync(storage, project, id, "SCRIPT-" + id)));
        foreach (var execution in pair)
        {
            var result = execution.Result;
            Console.WriteLine(string.Join("\n", ScriptBench.Describe(result)));
            bool a = result.StationId == "A";
            if (!result.Simulation || !result.EvidenceComplete || result.State != TestRunState.Completed ||
                result.Verdict != (a ? TestVerdict.Pass : TestVerdict.Fail) || result.Steps.Count != (a ? 6 : 5) ||
                result.Steps.Any(s => s.DeviceEvidence?.Single().Role != "bench") ||
                Math.Abs(result.Steps[^1].Outputs["value"].Number - (a ? 4.98 : -1.6)) > 1e-9)
                throw new Exception("Incorrect scripted branch or device");
        }
        var release = Publisher.Publish(storage, "LoadSweep", 0, project, default);
        var ids = new[] { "A", "B", "C", "D" }.Select(id => new StationInput(id, "JS-" + id)).ToArray();
        var batch = await ScriptBench.BatchAsync(storage, release, ids, default, _ => { });
        if (batch.Results.Count(r => r.Verdict == TestVerdict.Pass && r.Steps.Count == 6) != 3 ||
            batch.Results[3].Verdict != TestVerdict.Fail || batch.Results[3].Steps.Count != 5 ||
            batch.Results.Any(r => r.CampaignId != batch.Id || r.Purpose != TestRunPurpose.Simulation ||
                !r.EvidenceComplete || r.Inputs["project"].Text != "LoadSweep"))
            throw new Exception("Four station script run failed");
        var key = new RunKey(batch.Id, batch.Results[3].StationRunId);
        var delivery = new LocalDelivery(storage);
        await delivery.DeliverAsync(key);
        File.AppendAllText(Path.Combine(batch.Directory, "source", "items.js"), "// changed");
        var altered = await new RunArchive(storage).ReadAsync(key);
        if (altered.IntegrityVerified || !altered.Evidence.Contains("脚本快照"))
            throw new Exception("Missing source warning");
        try { await delivery.DeliverAsync(key); throw new Exception("Changed source delivered"); }
        catch (InvalidDataException) { }
        var changed = new ScriptProject("function exchange() { return 9; }", "function evaluate(i, v) { return v * 2; }",
            "function* flow() { yield test('double','read',0,'times2','V',18,18); }");
        Publisher.Publish(storage, "LoadSweep", 1, changed, default);
        try { await ScriptBench.BatchAsync(storage, release, ids, default, _ => { }); throw new Exception("Stale release accepted"); }
        catch (InvalidOperationException) { }
        var file = Path.Combine(storage, "published", "LoadSweep", "00000002.json");
        File.WriteAllText(file, File.ReadAllText(file).Replace("return 9", "return 7"));
        try { ScriptRelease.Latest(storage, "LoadSweep"); throw new Exception("Modified source accepted"); }
        catch (InvalidDataException) { }
        changed.Save(folder, project);
        var second = await ScriptBench.RunAsync(storage, ScriptProject.Read(folder), "A", "SCRIPT-2");
        if (second.Result.PlanHash == pair[0].Result.PlanHash || second.Result.Verdict != TestVerdict.Pass ||
            second.Result.Steps.Single().Outputs["value"].Number != 18) throw new Exception("Script reload failed");
        var archived = await new RunArchive(storage).ReadAsync(pair[0].Key);
        if (!archived.ReportVerified || archived.Run.Inputs["sourceHash"].Text != original.Digest() ||
            ScriptProject.Read(Path.Combine(pair[0].Directory, "source")) != original ||
            !ScriptBench.Describe(archived.Run).SequenceEqual(ScriptBench.Describe(pair[0].Result)))
            throw new Exception("Missing script evidence");
        try { project.Save(folder, original); throw new Exception("External change overwritten"); }
        catch (IOException) { }
        var endless = project with { Flow = "function* flow(){while(true) yield test('x','load',1,'identity','A',1,1);}" };
        var capped = await ScriptBench.RunAsync(storage, endless, "B", "LIMIT");
        if (capped.Result.State != TestRunState.Error || capped.Result.Steps.Count != 65 ||
            !ScriptBench.Describe(capped.Result).Any(s => s.Contains("64 项"))) throw new Exception("Unbounded flow");
        using (var cancellation = new CancellationTokenSource())
        {
            var run = ScriptBench.RunAsync(storage, endless, "B", "CANCEL", cancellation.Token);
            cancellation.Cancel();
            try
            {
                var cancelled = await run.WaitAsync(TimeSpan.FromSeconds(10));
                if (cancelled.Result.State != TestRunState.Cancelled) throw new Exception("Script cancel: " + cancelled.Result.State);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        }
        foreach (var invalid in new[] { project with { Driver = "function exchange( {" },
            project with { Items = "let a = 0;" }, project with { Flow = "function* flow(){ while(true){} }" },
            project with { Flow = "function* flow(){ yield test('x','x',0,'x','V',2,1); }" } })
        {
            try { ScriptBench.Check(invalid, "A", "X", default); throw new Exception("Invalid project accepted"); }
            catch (InvalidDataException ex) { Console.WriteLine(ex.Message); }
        }
        foreach (var invalid in new[] { project with { Driver = "function exchange(){throw new Error('bad driver');}" },
            project with { Items = "function evaluate(){return NaN;}" },
            project with { Flow = "function* flow(){yield test('x','load',1,'identity','A',0,2); throw new Error('broken flow');}" } })
        {
            var failed = await ScriptBench.RunAsync(storage, invalid, "A", "BAD");
            Console.WriteLine(string.Join("\n", ScriptBench.Describe(failed.Result)));
            if (failed.Result.State != TestRunState.Error || failed.Result.Verdict == TestVerdict.Pass)
                throw new Exception("Unexpected script fault verdict");
        }
    }
}
