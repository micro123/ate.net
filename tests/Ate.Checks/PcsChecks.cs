using Ate;
using Ate.Scripts;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    public static void Pcs(string root, string[] args)
    {
        RecordOnly(root);
        Console.WriteLine("PCS checks passed");
    }

    private static TestRunResult Simulate(string root, VisualProject project) =>
        VisualRun.Execute(root, project, [new("A", "SIM-A")], default).GetAwaiter().GetResult().Results.Single();

    private static void RecordOnly(string root)
    {
        Block meter = new("v", BlockKind.Read, "电压", Unit: "V");
        Block report = new("out", BlockKind.Report, "端口读数", Input: "v", Unit: "V");
        var p = new VisualProject("Record", [meter, report]) { Template = ReportTemplate.Default };
        Reject(() => VisualRun.Check(p with { Blocks = [meter] }));
        Reject(() => VisualRun.Check(p with { Blocks = [meter, report with { Input = "" }] }));
        Reject(() => VisualRun.Check(p with { Blocks = [meter, report with { Unit = "A" }] }));
        var image = RunPackage.Open(RunPackage.Publish(root, p));
        foreach (bool mixed in new[] { false, true })
        {
            var project = mixed ? p with { Blocks = [meter, report, new("ok", BlockKind.Check, "电压规格", Input: "v",
                Low: 4, High: 6, Unit: "V")] } : image.Visual!;
            var batch = VisualRun.Execute(root, project, [new("A", "SIM-A")], default).GetAwaiter().GetResult();
            var r = batch.Results.Single();
            Check(r.State == TestRunState.Completed && r.EvidenceComplete &&
                r.Verdict == (mixed ? TestVerdict.Pass : TestVerdict.NotEvaluated), $"record verdict {r.State} {r.Verdict}");
            var html = File.ReadAllText(Path.Combine(batch.Directory, "reports", "A", "summary.html"));
            Check(ScriptBench.Rows(r)[0].Rule == "仅记录" && ScriptBench.Measurements(r).Length == (mixed ? 1 : 0) &&
                ScriptBench.Describe(r).Any(s => s.Contains("仅记录")) && html.Contains("仅记录") &&
                html.Contains("端口读数") && html.Contains("5.01") && (mixed ? html.Contains("1 / 1</p>") :
                html.Contains("待复核") && !html.Contains("<meter")), "report summary for unjudged values");
        }
    }
}
