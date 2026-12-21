using Ate.Scripts;
using System.Diagnostics;

internal static partial class ManagedChecks
{
    // One fresh build and one real Studio worker per invocation. The built-in
    // sweep exchanges only simulated values. No device, project or disk cache.
    private static async Task StartupPerformance(ScriptProject source)
    {
        long start = Stopwatch.GetTimestamp();
        var image = ManagedCompiler.Build(source, default);
        var build = Stopwatch.GetElapsedTime(start);
        const int warmup = 4, points = 64;
        var run = new ManagedStart(image, "A", "PERF", 5, Enumerable.Repeat(0.5, warmup + points).ToArray(), null);
        var times = new double[points * 4];
        long stopping;
        TimeSpan ready;
        start = Stopwatch.GetTimestamp();
        await using (var worker = new ManagedWorker(null))
        {
            var call = await worker.Next(run, 0, default);
            ready = Stopwatch.GetElapsedTime(start);
            Check(call is { Kind: "supply", Values: [5] }, "initial supply request");
            for (int i = -warmup; i < points; ++i)
            {
                async Task<ManagedCall> Reply(int offset, double value)
                {
                    long begin = Stopwatch.GetTimestamp();
                    var next = await worker.Next(null, value, default);
                    if (i >= 0) times[i * 4 + offset] = Stopwatch.GetElapsedTime(begin).TotalMicroseconds;
                    return next;
                }
                Check(await Reply(0, i == -warmup ? 0 : 1) is { Kind: "load", Values: [0.5] }, "load request");
                Check((await Reply(1, 0)).Kind == "query:MEAS:VOLT?", "voltage query");
                Check((await Reply(2, 5)).Kind == "query:MEAS:CURR?", "current query");
                Check(await Reply(3, 0.5) is { Kind: "check:Output", Values: [5, 0.5, 2.5] }, "power check");
            }
            Check((await worker.Next(null, 1, default)).Kind == "done", "worker did not finish");
            stopping = Stopwatch.GetTimestamp();
        }
        var stop = Stopwatch.GetElapsedTime(stopping);
        Array.Sort(times);
        using var process = Process.GetCurrentProcess();
        Console.WriteLine(FormattableString.Invariant($"build_ms\t{build.TotalMilliseconds:F3}\t{image.Procedure.DllHash}\t{image.Procedure.PdbHash}"));
        Console.WriteLine(FormattableString.Invariant($"ready_ms\t{ready.TotalMilliseconds:F3}"));
        Console.WriteLine(FormattableString.Invariant($"reply_p50_us\t{times[times.Length / 2]:F2}"));
        Console.WriteLine(FormattableString.Invariant($"reply_p95_us\t{times[(int)Math.Ceiling(times.Length * 0.95) - 1]:F2}"));
        Console.WriteLine(FormattableString.Invariant($"stop_ms\t{stop.TotalMilliseconds:F3}"));
        Console.WriteLine($"peak_bytes\t{process.PeakWorkingSet64}");
    }

    private static void CheckEditorSession(ScriptProject source, ScriptProject rebound)
    {
        var session = new ManagedCompiler.EditorSession();
        var original = source.AddFile("lib/Helper.cs", "public class Helper { public static int Read() => 1; }");
        var broken = original.WithSource(4, "public class Helper { public static int Read() => false; }");
        var renamed = original.WithSource(4, "public class Helper { public static int Query() => 1; }");

        void Diagnose(ScriptProject project, bool invalid)
        {
            try
            {
                ManagedCompiler.Diagnose(project, default, session);
                Check(!invalid, "old diagnostic result reused after an extra file changed");
            }
            catch (ManagedCompileError error) when (invalid)
            {
                Check(error.Diagnostics.Any(d => d.File == "lib/Helper.cs" && d.Code == "CS0029"),
                    "missing changed-file diagnostic");
            }
        }

        Diagnose(original, false);
        Diagnose(broken, true);
        CheckDiagnosticInvalidation(original, renamed, rebound, session);
        Reject<OperationCanceledException>(() => ManagedCompiler.Diagnose(original, new(true), session), "cancelled editor analysis");
        Diagnose(rebound, false);
        Diagnose(source, false);
        Check(ManagedCompiler.EntrySource(original, true, "Helper", session) == null &&
            ManagedCompiler.EntrySource(original, false, "Helper", session)?.File == "lib/Helper.cs",
            "driver and procedure compilations stay separate");

        Parallel.For(0, 12, i =>
        {
            if (i % 3 == 0) { Diagnose(broken, true); return; }
            var project = i % 3 == 1 ? original : renamed;
            string method = i % 3 == 1 ? "Read" : "Query";
            int at = project.Source(4).IndexOf(method, StringComparison.Ordinal);
            var info = ManagedCompiler.Inspect(project, 4, at + 1, session);
            Check(info?.File == "lib/Helper.cs" && info.Signature.Contains(method, StringComparison.Ordinal),
                "concurrent lookup must use the requested project's semantic model");
        });
        Diagnose(original, false);
        Console.WriteLine("Managed editor snapshot, rebind, cancellation, simultaneous diagnostics and symbol queries passed.");
    }

    private static void CheckDiagnosticInvalidation(ScriptProject original, ScriptProject renamed,
        ScriptProject rebound, ManagedCompiler.EditorSession session)
    {
        static ManagedDiagnostic[] Errors(ScriptProject project, ManagedCompiler.EditorSession? current)
        {
            try { ManagedCompiler.Diagnose(project, default, current); }
            catch (ManagedCompileError error) { return error.Diagnostics; }
            throw new InvalidOperationException("A stale editor result hid a compilation error.");
        }
        ManagedDiagnostic[] Compare(ScriptProject project, string? code = null)
        {
            var fresh = Errors(project, null);
            Check(fresh.Length > 0 && (code == null || fresh[0].Code == code) &&
                Errors(project, session).SequenceEqual(fresh) && Errors(project, session).SequenceEqual(fresh),
                "editor must reproduce fresh diagnostics including their order and physical source spans");
            return fresh;
        }

        const string caller = "public static class Caller { public static int Use() => Helper.Read(); }";
        ManagedCompiler.Diagnose(original.AddFile("lib/Caller.cs", caller), default, session);
        var errors = Compare(renamed.AddFile("lib/Caller.cs", caller), "CS0117");
        Check(errors[0].File == "lib/Caller.cs", "changed dependency failed to invalidate the unedited caller");
        ManagedCompiler.Diagnose(original, default, session);
        var rule = original.AddFile("drivers/Rule.cs", "public class Rule { public int Count => System.Environment.ProcessorCount; }");
        Compare(rule, "ATE1007");
        Compare(rule with { Flow = rule.Flow.Replace("bench.Nominal", "bench.Missing") }, "CS1061");
        Compare(original with { Driver = original.Driver.Replace("public sealed class", "internal sealed class") }, "ATE1001");
        Compare(original with { Lab = rebound.Lab });
        ManagedCompiler.Diagnose(original, default, session);
        Reject<OperationCanceledException>(() => ManagedCompiler.Diagnose(original, new(true), session),
            "cancelled request for a verified compilation");

        var many = original;
        for (int i = 0; i < 4; ++i)
            many = many.AddFile($"lib/Part{i}.cs", $"public static class Part{i} {{" +
                string.Join("\n", Enumerable.Range(0, 32).Select(n => $"public static int M{n}() => Helper.Read();")) + "}");
        ManagedCompiler.Diagnose(many, default, session);
        var limited = Compare(many.WithSource(4, renamed.Source(4)), "CS0117");
        Check(limited.Length == 80 && limited[0].File == "lib/Part0.cs" && limited[^1].File == "lib/Part2.cs" &&
            limited[^1].Line == 16, "stable first 80 diagnostics from unchanged callers");
    }

    // Same in-memory project and SDK. Compare a fresh semantic analysis with
    // the edit session without involving UI scheduling, background debounce or IO.
    private static void EditorPerformance(ScriptProject source)
    {
        for (int i = 0; i < 14; ++i)
            source = source.AddFile($"lib/Module{i}.cs", $"public static class Module{i} {{" +
                string.Join("\n", Enumerable.Range(0, 8).Select(m => $"public static int Read{m}(int x) => x + {m};")) + "}");
        var changed = source with { Flow = source.Flow + "\n// edit" };
        var driverEdit = source with { Driver = source.Driver + "\n// edit" };
        var prefix = source with { Flow = source.Flow.Replace("bench.MeasureVoltageAsync", "bench.MeasureVol") };
        int at = source.Flow.IndexOf("MeasureVoltageAsync", StringComparison.Ordinal);
        Check(at >= 0, "expected editor target");
        Console.WriteLine("case\tfresh_us\tsession_us\tfresh_B\tsession_B");
        Compare("completion", 16, (editor, _) =>
            Check(ManagedCompiler.Complete(prefix, 2, at, "MeasureVol", editor).SequenceEqual(["MeasureVoltageAsync"]), "completion"));
        Compare("signature", 16, (editor, _) =>
            Check(ManagedCompiler.Inspect(source, 2, at + 1, editor)?.Signature.Contains("MeasureVoltageAsync") == true, "signature"));
        Compare("edit+diagnose", 2, (editor, i) =>
            ManagedCompiler.Diagnose(i == 0 ? changed : source, default, editor), local: false);
        Compare("driver+diagnose", 2, (editor, i) =>
            ManagedCompiler.Diagnose(i == 0 ? driverEdit : source, default, editor), local: false);
        Compare("repeat-diagnose", 2, (editor, _) =>
            ManagedCompiler.Diagnose(source, default, editor), local: false);

        static void Compare(string name, int calls, Action<ManagedCompiler.EditorSession?, int> action, bool local = true)
        {
            var session = new ManagedCompiler.EditorSession();
            const int batches = 9;
            double[][] times = [new double[batches], new double[batches]];
            long[][] bytes = [new long[batches], new long[batches]];
            for (int round = -2; round < batches; ++round)
            {
                if (round == 0) { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
                for (int pass = 0; pass <= 1; ++pass)
                {
                    int variant = (pass + round) & 1;
                    var editor = variant == 0 ? null : session;
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    long start = Stopwatch.GetTimestamp();
                    for (int i = 0; i < calls; ++i) action(editor, i);
                    var elapsed = Stopwatch.GetElapsedTime(start);
                    if (round < 0) continue;
                    times[variant][round] = elapsed.TotalMicroseconds / calls;
                    bytes[variant][round] = (GC.GetAllocatedBytesForCurrentThread() - before) / calls;
                }
            }
            string Format(int slot) => local ? bytes[slot].Order().ElementAt(batches / 2).ToString() : "-";
            Console.WriteLine(FormattableString.Invariant(
                $"{name}\t{times[0].Order().ElementAt(4):F2}\t{times[1].Order().ElementAt(4):F2}\t{Format(0)}\t{Format(1)}"));
        }
    }
}
