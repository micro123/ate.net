using Ate.Scripts;
using System.Diagnostics;

internal static partial class ManagedChecks
{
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

    // Same in-memory project and SDK. Compare a fresh semantic analysis with
    // the edit session without involving UI scheduling, background debounce or IO.
    private static void EditorPerformance(ScriptProject source)
    {
        for (int i = 0; i < 14; ++i)
            source = source.AddFile($"lib/Module{i}.cs", $"public static class Module{i} {{" +
                string.Join("\n", Enumerable.Range(0, 8).Select(m => $"public static int Read{m}(int x) => x + {m};")) + "}");
        var changed = source with { Flow = source.Flow + "\n// edit" };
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
