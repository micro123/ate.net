using Ate;
using Ate.Scripts;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    public static void Pcs(string root, string[] args)
    {
        RecordOnly(root);
        Arithmetic(root);
        CalculatorUi(root);
        Console.WriteLine("PCS checks passed");
    }

    private static TestRunResult Simulate(string root, VisualProject project) =>
        VisualRun.Execute(root, project, [new("A", "SIM-A")], default).GetAwaiter().GetResult().Results.Single();

    private static void Arithmetic(string root)
    {
        Block a = new("a", BlockKind.Constant, "功率 A", Value: 20, Unit: "kW");
        Block b = new("b", BlockKind.Constant, "功率 B", Value: 5, Unit: "kW");
        Block op = new("op", BlockKind.Add, "算式", Input: "a", Unit: "kW") { InputB = "b" };
        Block result = new("r", BlockKind.Report, "结果", Input: "op", Unit: "kW");
        var p = new VisualProject("Math", [a, b, op, result]);
        Reject(() => VisualRun.Check(p with { Blocks = [a, b, op with { InputB = null }, result] }));
        Reject(() => VisualRun.Check(p with { Blocks = [a, b with { Disabled = true }, op, result] }));
        Reject(() => (p with { Blocks = [a, op, b, result] }).Validate());
        Reject(() => (p with { Blocks = [a, b with { Unit = "W" }, op, result] }).Validate());
        Reject(() => (p with { Blocks = [a, new("g", BlockKind.Group, "组"), b with { Parent = "g" }, op, result] }).Validate());
        Reject(() => (p with { Blocks = [a, b, op, result with { InputB = "a" }] }).Validate());
        Reject(() => (p with { Blocks = [a, b with { Kind = BlockKind.Capture }, op, result] }).Validate());
        Check(ScalarMath.Unit(BlockKind.Multiply, "V", "A") == "W" && ScalarMath.Unit(BlockKind.Divide, "V", "A") == "Ω", "unit inference");
        var convert = new Block("op", BlockKind.ConvertUnit, "换算", Input: "a", Unit: "W");
        Check(ScriptBench.Readings(Simulate(root, p with { Blocks = [a, convert, result with { Unit = "W" }] })).Single().Value == 20000,
            "kW to W");
        Reject(() => (p with { Blocks = [a, convert with { Unit = "V" }] }).Validate());
        var expression = new Block("calc", BlockKind.Ratio, "效率", Input: "a", Unit: "%") { InputB = "op" };
        Check(ScalarMath.Expression(expression, p.Blocks) == "功率 A ÷ (功率 A + 功率 B) × 100", "expand formula");
        foreach (var (kind, expected) in new (BlockKind, double)[] {
            (BlockKind.Add, 25), (BlockKind.Subtract, 15), (BlockKind.Divide, 4), (BlockKind.Multiply, 100),
            (BlockKind.Ratio, 400), (BlockKind.Lesser, 5), (BlockKind.Greater, 20) })
        {
            var step = ScalarMath.Connect(op with { Kind = kind }, "a", "b", p.Blocks);
            var expr = p with { Blocks = [a, b, step, result with { Unit = step.Unit }] };
            var copy = RunPackage.Open(RunPackage.Publish(root, expr)).Visual!;
            Check(ScriptBench.Readings(Simulate(root, copy)).Single().Value == expected, "operator " + kind);
            if (kind == BlockKind.Ratio)
                Check(Simulate(root, expr with { Blocks = [a, b with { Value = 0 }, ..expr.Blocks[2..]] }).State == TestRunState.Error, "zero");
        }
    }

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
