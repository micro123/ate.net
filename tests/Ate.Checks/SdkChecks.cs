using System.Diagnostics;
using Ate;
using Ate.Scripts;
using SimpleSharp.TestEngine;

internal static class SdkChecks
{
    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    public static async Task Run(string root, string[] args)
    {
        var sample = Templates.Sdk();
        using (var ui = new StudioFixture(Path.Combine(root, "ide"), Path.GetFullPath("build/validation"), args))
        {
            ui.Model.ProjectName = "AsyncTemplate";
            ui.Session.PressKey(SimpleSharp.Gui.Key.N, SimpleSharp.Gui.KeyModifiers.Ctrl | SimpleSharp.Gui.KeyModifiers.Alt);
            ui.Session.WaitForIdle();
            Check(ui.Model.ScriptSource == sample.Flow && ui.Model.DocumentSource(3) == sample.Lab, "new SDK: " + ui.Model.ScriptStatus);
            ui.Click("RunKey");
            ui.Wait();
            Check(ui.Model.ScriptOutput.Contains("峰峰值") && ui.Model.ScriptStatus.Contains("Pass"), ui.Model.ScriptOutput);
            ui.Capture("sdk");
        }
        var primary = await ScriptBench.RunAsync(root, sample, "A", "SDK1");
        Check(primary.Result.Verdict == TestVerdict.Pass && primary.Result.Steps.Count == 4,
            string.Join(" ", ScriptBench.Describe(primary.Result)));
        var sampleReport = await new RunArchive(root).ReadAsync(primary.Key);
        Check(sampleReport.ReportVerified && sampleReport.Trace is { Period: 0.0001, Samples.Length: 128 } &&
            Math.Abs(primary.Result.Steps[2].Outputs["value"].Number - 0.04) < 1e-9, "SDK result and waveform");
        static string Action(string code) => "async function flow(station, serial) { " + code + " }";
        const string read = "ate.device('meter').read('read', 0, {low:4,high:6})";
        var recipe = Templates.Laboratory(Templates.Demo() with { SdkVersion = "1.0" });
        var asyncRecipe = recipe with { Flow = Action("""
            const results = await ate.sequence();
            if (ate.version !== "1.0" || ate.station !== station || ate.serial !== serial ||
                !Object.isFrozen(results) || results.length !== 4 || !results[1].pass ||
                results[1].raw !== results[1].value || results[1].verdict !== "Pass" ||
                results[2].waveform.samples.length !== 128) throw new Error("bad result");
            """) };
        foreach (var project in new[] { asyncRecipe, recipe, Templates.Laboratory(Templates.Demo()) })
        {
            var run = await ScriptBench.RunAsync(root, project, "A", "COMPAT");
            Check(run.Result.Verdict == TestVerdict.Pass && run.Result.Steps.Count == 4,
                string.Join(" ", ScriptBench.Describe(run.Result)));
        }

        void Refuse(ScriptProject project, string reason)
        {
            try { ScriptBench.Check(project, "A", "BAD", default); }
            catch (InvalidDataException ex) when (ex.Message.Contains(reason)) { return; }
            throw new Exception("Expected rejection " + reason);
        }
        Refuse(sample with { Lab = (Templates.Demo() with { SdkVersion = "2.0" }).Text() }, "不支持脚本 SDK");
        Refuse(sample with { Flow = Action("await ate.device('missing').read('x', 1);") }, "Unknown virtual device");
        Refuse(sample with { Flow = Action(read + ";") }, "Missing await");
        Refuse(sample with { Flow = Action($"await Promise.all([{read}, {read}]);") }, "Await each");
        Refuse(sample with { Flow = Action("await ate.run('纹波', 999, {low:0,high:1});") }, "outside library");
        Refuse(sample with { Flow = Action("await new Promise(() => {});") }, "unsupported operation");
        Refuse(sample with { Items = sample.Items + "\nate.item('peakToPeak', () => 1);" }, "duplicate");
        Refuse(sample with { Flow = Action($"await {read.Replace("low:4", "timeoutMs:0,low:4")};") }, "超时");

        async Task<ScriptRun> ExpectError(ScriptProject project, string message)
        {
            var failed = await ScriptBench.RunAsync(root, project, "B", "SDKERR");
            var detail = string.Join(" ", ScriptBench.Describe(failed.Result));
            Check(failed.Result.State == TestRunState.Error && detail.Contains(message), "expected " + message + " " + detail);
            Check(VirtualLease.InUse == 0, "leaked resource");
            return failed;
        }
        await ExpectError(sample with { Items = "ate.item('peakToPeak', async () => { throw Error('bad item'); });" }, "bad item");
        await ExpectError(sample with { Driver = sample.Driver.Replace("return amps;", "return NaN;") }, "virtual reading");
        await ExpectError(sample with { Driver = sample.Driver.Replace("return amps;", "return Promise.reject(Error('reject load'));") }, "reject load");
        var brokenFlow = await ExpectError(sample with { Flow = Action($"await {read}; throw Error('after read');") }, "after read");
        Check(brokenFlow.Result.Steps[0].Outputs["value"].Number == 5, "reading before rejection");

        var delayed = sample with { Flow = Action("await ate.device('meter').read('read',0,{low:4,high:6,delayMs:3000,timeoutMs:100});") };
        var timer = Stopwatch.StartNew();
        await ExpectError(delayed, "超时");
        Check(timer.Elapsed.TotalSeconds < 2, "operation not bounded");
        Console.WriteLine($"100 ms timeout completed in {timer.ElapsedMilliseconds} ms including startup and report");
        using (var cancellation = new CancellationTokenSource())
        {
            var waiting = delayed with { Flow = delayed.Flow.Replace("timeoutMs:100", "timeoutMs:5000") };
            var task = Task.Run(() => ScriptBench.RunAsync(root, waiting, "B", "SDKCANCEL", cancellation.Token));
            timer.Restart();
            while (VirtualLease.InUse == 0 && timer.Elapsed.TotalSeconds < 6 && !task.IsCompleted) await Task.Delay(5);
            Check(VirtualLease.InUse == 1, "operation must be pending");
            timer.Restart();
            cancellation.Cancel();
            try
            {
                var cancelled = await task.WaitAsync(TimeSpan.FromSeconds(3));
                Check(cancelled.Result.State == TestRunState.Cancelled, "cancellation result " + cancelled.Result.State);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            Check(VirtualLease.InUse == 0 && timer.Elapsed.TotalSeconds < 3, "cancellation cleanup");
            Console.WriteLine($"Cancellation and resource release in {timer.ElapsedMilliseconds} ms");
        }
        var recovered = await ScriptBench.RunAsync(root, sample, "B", "RECOVER");
        Check(recovered.Result.Verdict == TestVerdict.Pass && VirtualLease.InUse == 0, "reacquired");

        var work = Path.Combine(root, "source");
        Publisher.Publish(work, "Async", 0, sample, default);
        string file = Path.Combine(root, "sdk.atepkg");
        Publisher.Export(work, "Async", 1, file);
        Directory.Delete(work, true);
        var storage = Path.Combine(root, "runner");
        if (args.Contains("--published"))
        {
            using var runner = Process.Start(new ProcessStartInfo(Path.GetFullPath("build/managed/publish/Ate.Runner/release/Ate.Runner.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { "--run", file, storage, "SDK-A", "SDK-B", "SDK-C", "SDK-D" }
            })!;
            await runner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Check(runner.ExitCode == 1, $"Runner returned {runner.ExitCode}");
        }
        else await RunPackage.Open(file).RunAsync(storage, "ABCD".Select(s => new StationInput($"{s}", $"SDK-{s}")).ToArray(), default);
        var archive = new RunArchive(storage);
        var rows = (await archive.SearchAsync("SDK-")).Rows;
        Check(rows.Length == 4, "published count");
        foreach (var row in rows)
        {
            var saved = await archive.ReadAsync(row.Key);
            Check(saved.ReportVerified && saved.Trace?.Samples.Length == 128 && saved.Run.Steps.Count == 4 &&
                saved.Run.Verdict == (row.Station == "D" ? TestVerdict.Fail : TestVerdict.Pass), row.Serial);
        }
        Console.WriteLine("SDK 1.0 async operations, cancellation, recovery, legacy projects and frozen package verified.");
    }
}
