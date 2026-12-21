using System.Diagnostics;
using System.Text.Json;
using SimpleSharp.Core.IO;
using SimpleSharp.Core.Processes;
using Ate;
using Ate.Scripts;
using SimpleSharp.TestEngine;

internal static partial class ManagedChecks
{
    private static async Task CheckWorkerFrames(ManagedImage image)
    {
        var wire = ManagedWireContext.Strict;
        var start = new ManagedStart(image, "A", "工作进程", 5, [0.5], null);
        var pause = new ScriptPause("Meter.cs", 3, "变量", "stack", ["a"], "watch", 1)
        {
            Frames = [new("F", "Meter.cs", 3)], Locals = [new("a", "1", "int")]
        };
        var call = new ManagedCall("pause", Pause: pause);
        var reply = new ManagedReply(5, DebugAction.Over);
        Check(JsonSerializer.Serialize(start, wire.ManagedStart) == JsonSerializer.Serialize(start) &&
            JsonSerializer.Serialize(call, wire.ManagedCall) == JsonSerializer.Serialize(call) &&
            JsonSerializer.Serialize(reply, wire.ManagedReply) == JsonSerializer.Serialize(reply),
            "generated JSON metadata preserves the existing worker format");
        Reject<JsonException>(() => JsonSerializer.Deserialize("{}", wire.ManagedStart), "missing start fields");
        Reject<JsonException>(() => JsonSerializer.Deserialize("{\"extra\":0}", wire.ManagedReply), "unknown reply field");
        Reject<JsonException>(() => JsonSerializer.Deserialize("{\"Value\":0,\"Value\":1}", wire.ManagedReply), "duplicate reply field");

        var starts = new LengthPrefixedFrames(ManagedImage.MaxBytes);
        var calls = new LengthPrefixedFrames(128 * 1024);
        var replies = new LengthPrefixedFrames(4096);
        foreach (byte[] tail in new byte[][] { [], [1, 0], [2, 0, 0, 0, 123], [1, 16, 0, 0],
            replies.Encode("{\"extra\":0}"u8) })
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await using var child = InteractiveProcess.Start(new ProcessStartInfo(ScriptWorker.Executable())
            {
                ArgumentList = { "--managed-worker" }
            });
            var input = child.StandardInput.BaseStream;
            var output = child.StandardOutput.BaseStream;
            await starts.WriteAsync(input, JsonSerializer.SerializeToUtf8Bytes(start), timeout.Token, flush: true);
            Check(JsonSerializer.Deserialize<ManagedCall>(await calls.ReadAsync(output, timeout.Token), RunPackage.Strict)
                is { Kind: "supply" }, "worker accepted the original start frame");
            if (tail.Length > 0) await input.WriteAsync(tail, timeout.Token);
            await child.CompleteInputAsync();
            Check(JsonSerializer.Deserialize<ManagedCall>(await calls.ReadAsync(output, timeout.Token), RunPackage.Strict)
                is { Kind: "error" } && await child.WaitForExitAsync(timeout.Token) == 1,
                "parent EOF or invalid reply must retire the waiting worker without a forced kill");
        }
    }

    private static async Task CheckExecution(string root, ScriptProject source, ManagedImage image)
    {
        await CheckWorkerFrames(image);
        var lab = LabPlan.Parse(source.Lab!);
        var archive = new RunArchive(root);
        async Task<ScriptRun> Execute(ScriptProject project, string serial, string station = "A",
            CancellationToken token = default, DebugPoint? debug = null)
        {
            var output = project == source && debug == null ? image : ManagedCompiler.Build(project, token, debug?.Plan);
            var run = await ScriptBench.RunManagedAsync(root, project, output, station, serial, token, "Sweep", debug);
            string evidence = string.Join(" ", ScriptBench.Describe(run.Result));
            Check(run.Result.Simulation && run.Result.Operations is { } ops &&
                ops.TakeLast(4).Select(o => o.Operation).SequenceEqual(["disableInput", "disableOutput", "readInput", "readOutput"]) &&
                ops.All(o => o.CallbackReturned && o.StateKnown == true && o.Retirement != null), "cleanup " + evidence);
            Check(VirtualLease.InUse == 0 && BenchReservation.InUse == 0, "resource leak after " + serial);
            var history = await archive.ReadAsync(run.Key);
            Check(history.Run.State == run.Result.State && history.Run.Verdict == run.Result.Verdict &&
                history.Run.Inputs["sourceHash"].Text == project.Digest() && history.FilesVerified, "history " + history.Evidence);
            if (run.Result.State == TestRunState.Completed)
                Check(history.ReportVerified && history.IntegrityVerified && history.Run.EvidenceComplete, "report " + history.Evidence);
            return run;
        }

        static void Values(ScriptRun run, params double[] expected)
        {
            var values = ScriptBench.Measurements(run.Result);
            Check(values.Length == expected.Length && values.Select((v, i) => Math.Abs(v.Value - expected[i]) < 1e-10).All(ok => ok),
                "unexpected measurements " + string.Join(" ", ScriptBench.Describe(run.Result)));
        }
        async Task<ScriptRun> Error(ScriptProject project, string serial, string message)
        {
            var run = await Execute(project, serial);
            var detail = string.Join(" ", ScriptBench.Describe(run.Result));
            Check(run.Result.State == TestRunState.Error && detail.Contains(message), $"expected {message}, got {detail}");
            return run;
        }

        var overload = source with { Lab = (lab with
        {
            Sequence = [..lab.Sequence[..2], lab.Sequence[2] with { Argument = 2 }, lab.Sequence[0]]
        }).Text() };
        var failure = await Execute(overload, "CS-FAIL");
        Check(failure.Result.State == TestRunState.Completed && failure.Result.Verdict == TestVerdict.Fail, "overload");
        Values(failure, 4.99, 0, 0, 4.975, .5, 2.4875, 4.93, 2, 9.86);
        var injected = await Execute(source with { Lab = (lab with { FaultStation = "D" }).Text() }, "CS-FAULT", "D");
        Check(injected.Result.Verdict == TestVerdict.Fail, "D station did not fail");
        Values(injected, 4.74, 0, 0);
        await Error(source with { Lab = (lab with { UnseatedStation = "A" }).Text() }, "CS-SEAT", "未就位");
        await Error(source with { Items = source.Items.Replace("voltage * current", "new Watts(100)") },
            "CS-POWER", "回读不一致");
        await Error(source with { Driver = source.Driver.Replace("MEAS:VOLT?", "BAD?") }, "CS-QUERY", "BAD?");
        await Error(source with { Flow = source.Flow.Replace("SetLoadAsync(point", "SetLoadAsync(new Amperes(2)") },
            "CS-STIMULUS", "与台架不符");
        var before = "var voltage = await";
        ScriptProject Inject(string statement) => source with { Flow = source.Flow.Replace(before, statement + "\n            " + before) };
        await Error(Inject("if (point.Value == 0) return;"), "CS-EMPTY", "没有提交完整测量");
        var thrown = Inject("if (point.Value > 0) throw new System.Exception(\"simulated error\");");
        var failed = await Error(thrown, "CS-EXCEPTION", $"LoadSweep.cs:{Line(thrown.Flow, "throw new")}");
        Values(failed, 4.99, 0, 0);
        var driverFailure = source with
        {
            Driver = source.Driver.Replace("new Amperes(await port.QueryNumberAsync(\"MEAS:CURR?\", token))",
                "new Amperes(await port.QueryNumberAsync(\"MEAS:CURR?\", token) + InvalidReading())")
                .Replace("public sealed class Meter : IMeterDriver\n{",
                    "public sealed class Meter : IMeterDriver\n{\n    private static double InvalidReading() =>\n" +
                    "        throw new System.Exception(\"bad current\");")
        };
        string expectedLocation = $"Meter.cs:{Line(driverFailure.Driver, "throw new")}";
        await Error(driverFailure, "CS-DRIVER-EXCEPTION", expectedLocation);
        var proceed = new DebugPoint(new([new("LoadSweep.cs", Line(source.Flow, before))], []),
            (_, _) => Task.FromResult(DebugAction.Resume));
        var driverDebug = await Execute(driverFailure, "CS-DRIVER-DEBUG", debug: proceed);
        string details = string.Join(" ", ScriptBench.Describe(driverDebug.Result));
        Check(driverDebug.Result.State == TestRunState.Error && details.Contains(expectedLocation) &&
            details.Contains("bad current"), "debug exception source " + details);
        var initialized = source with
        {
            Driver = source.Driver.Replace("public sealed class Meter : IMeterDriver\n{",
                "public sealed class Meter : IMeterDriver\n{\n    public Meter() { Init(); }\n" +
                "    private static void Init()\n    {\n        Verify(5);\n        static void Verify(int v) =>\n" +
                "            System.Math.Abs(v);\n    }")
        };
        ScriptPause? initialization = null;
        var onInit = new DebugPoint(new([new("Meter.cs", Line(initialized.Driver, "System.Math.Abs"))], ["v"]),
            (hit, _) => { initialization = hit; return Task.FromResult(DebugAction.Resume); });
        var boot = await Execute(initialized, "CS-INIT", debug: onInit);
        Check(boot.Result.Verdict == TestVerdict.Pass && initialization is { Watches: ["5"], Depth: 2 } &&
            initialization.Frames[0].Function == "Verify", "driver initializer " + string.Join(" ", ScriptBench.Describe(boot.Result)));
        var early = source with { Flow = source.Flow.Replace("break;", "break;\n            if (point.Value == 0) return;") };
        var shortRun = await Error(early, "CS-SHORT", "未完成全部");
        Values(shortRun, 4.99, 0, 0);
        var last = source with { Flow = source.Flow.Replace("break;", "break;\n            if (point.Value == 1) throw new System.Exception(\"late error\");") };
        var late = await Error(last, "CS-LAST", "late error");
        Values(late, 4.99, 0, 0, 4.975, .5, 2.4875, 4.96, 1, 4.96);
        var stalled = Inject("if (!token.CanBeCanceled) throw new System.Exception(\"missing token\"); await Task.Delay(30000, token);");
        var clock = Stopwatch.StartNew();
        await Error(stalled, "CS-TIMEOUT", "8 秒");
        Check(clock.Elapsed < TimeSpan.FromSeconds(14), "worker timeout was not bounded");

        using var stop = new CancellationTokenSource();
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var debug = new DebugPoint(new([new("LoadSweep.cs", Line(source.Flow, before), "point.Value == 0.5")], []),
            async (_, token) =>
            {
                paused.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
                return DebugAction.Resume;
            });
        var pending = Execute(source, "CS-CANCEL", token: stop.Token, debug: debug);
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(8));
        clock.Restart();
        stop.Cancel();
        var cancelled = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Check(cancelled.Result.State == TestRunState.Cancelled && cancelled.Result.Verdict == TestVerdict.Indeterminate,
            "cancellation " + string.Join(" ", ScriptBench.Describe(cancelled.Result)));
        Console.WriteLine($"C# cancellation, readback, retirement, report and reopen in {clock.ElapsedMilliseconds} ms.");
        var normal = await Execute(source, "CS-RECOVER");
        Check(normal.Result.Verdict == TestVerdict.Pass && normal.Result.Operations!.Count == 14, "post-cancel recovery");
        Values(normal, 4.99, 0, 0, 4.975, .5, 2.4875, 4.96, 1, 4.96);
        var sourceFile = Path.Combine(normal.Directory, "source", "Meter.cs");
        File.AppendAllText(sourceFile, "\n// stale");
        Check(!(await archive.ReadAsync(normal.Key)).IntegrityVerified, "edited snapshot undetected");
        Check(!AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name is "Meter" or "LoadSweep" or "BenchSdk"),
            "project binaries loaded into the parent");
        Console.WriteLine("C# overload, exception locations, invalid measurements, timeout, cancellation, recovery and history verified.");
    }
}
