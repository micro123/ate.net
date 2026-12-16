using System.Diagnostics;
using Ate;
using Ate.Visual;
using Ate.Scripts;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static async Task Acceptance(string root, string[] args)
    {
        string host = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Ate.Runner.exe" : "Ate.Runner");
        string storage = Path.Combine(root, "standalone");
        var packages = new[] { "", "-Custom" }.SelectMany(suffix => ProductModels.All.Select(m =>
            Path.Combine(root, "visual", "packages", m.Id + suffix + "-v1.atepkg"))).ToArray();
        var products = packages.Select(RunPackage.Open).ToArray();
        using var runner = new RunnerClient(storage, host);
        var wait = VisualExamples.LoadSweep();
        var slow = wait with { Blocks = [new("wait", BlockKind.Wait, "等待", Value: 5000), ..wait.Blocks] };
        runner.Load(RunPackage.Publish(root, slow));
        runner.Prepare("CANCEL-");
        runner.Request("start");
        var opening = Stopwatch.StartNew();
        while (!Directory.Exists(storage) || !Directory.EnumerateFiles(storage, "source.atevis", SearchOption.AllDirectories).Any())
        {
            Check(opening.Elapsed.TotalSeconds < 5, "start timeout");
            Thread.Sleep(5);
        }
        runner.Request("cancel");
        Check(runner.Request("wait").Status.Contains("取消"), "cancel");
        runner.Next();

        runner.Load(Path.Combine(root, "visual", "packages", "HandBuilt-v1.atepkg"));
        runner.Prepare("MANUAL-");
        runner.Request("start");
        var authored = runner.Request("wait");
        Check(authored.States.Take(3).All(x => x.StartsWith("合格")) && authored.States[3].StartsWith("超限"),
            "independent hand-built release " + authored.Status);
        runner.Next();

        bool soak = args.Contains("--visual-soak");
        int count = soak ? 2000 : args.Contains("--visual-stress") ? 128 : packages.Length;
        var clock = Stopwatch.StartNew();
        var ids = new HashSet<string>();
        int verified = 0;
        var archive = new RunArchive(storage);
        for (int batch = 0; batch < count; batch++)
        {
            int package = batch % products.Length;
            int index = package % ProductModels.All.Length;
            var product = products[package];
            var load = runner.Load(packages[package]);
            Check(!load.Running && load.Digest == product.Digest, "load without running");
            if (batch < 4) runner.Request("scan", serials: ["X1", "X2", "X3", "X4"], expected: false);
            string prefix = product.Operation.Prefix + batch.ToString("D5") + "-";
            runner.Prepare(prefix);
            runner.Request("start");
            var reply = runner.Request("wait");
            Check(reply.Finished && reply.ReceiptPending && reply.LastDirectory != null, reply.Status);
            string folder = reply.LastDirectory!;
            var batchId = Guid.Parse(Path.GetFileName(folder));
            Guid[] runs;
            await using (var data = new TestDataStore(Path.Combine(folder,"data"))) runs = TestHistory.RunIds(data).ToArray();
            Check(runs.Length == 4, "four station records");
            foreach (var id in runs)
            {
                var key = new RunKey(batchId, id);
                var record = await archive.ReadAsync(key);
                var run = record.Run;
                bool fault = run.StationId == "D";
                Check(run.DutId == prefix + run.StationId && ids.Add(run.DutId) && record.ReportVerified && record.IntegrityVerified &&
                    run.State == TestRunState.Completed && PlanIdentity.Of(run).Digest == product.Digest &&
                    run.Verdict == (fault ? TestVerdict.Fail : TestVerdict.Pass), run.DutId + " " + reply.Status);
                var values = ScriptBench.Measurements(run);
                Check(values.Length == new[] { 24, 32, 16, 24 }[index] &&
                    values.All(m => (m.Value >= m.Low && m.Value <= m.High) == (m.Verdict == TestVerdict.Pass)), "limits");
                double first = index switch
                {
                    0 => fault ? 4.894 : 4.979,
                    1 => fault ? .48 : -.02,
                    2 => 0,
                    _ => 20 - 10 * Math.Log10(1.00000625)
                };
                Check(Math.Abs(values[0].Value - first) < 1e-7, "reference " + run.DutId);
                string html = File.ReadAllText(Path.Combine(folder, "reports", run.StationId, "summary.html"));
                Check(html == HistoryReport.Build(product.Visual!.Template!, key, record).Html(), "report mismatch");
                verified++;
            }
            runner.Next();
            if (soak)
            {
                var delay = TimeSpan.FromHours(8 * (batch + 1d) / count) - clock.Elapsed;
                if (delay > TimeSpan.Zero) Thread.Sleep(delay);
            }
            if ((batch + 1) % 16 == 0 || batch + 1 == count)
            {
                runner.Process.Refresh();
                Console.WriteLine($"Runner {runner.Process.Id} batches {batch+1} reports {verified} elapsed {clock.Elapsed} private {runner.Process.PrivateMemorySize64} handles {runner.Process.HandleCount}");
            }
        }
        Check(ids.Count == count * 4 && (!soak || clock.Elapsed >= TimeSpan.FromHours(8)), "duration or serials");
    }
}
