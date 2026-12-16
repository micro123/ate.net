using Ate;
using Ate.Scripts;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    public static void Pcs(string root, string[] args)
    {
        RecordOnly(root);
        SyncRecords(root);
        RecorderChecks(root);
        InformationChecks(root);
        PcsLinks().GetAwaiter().GetResult();
        Arithmetic(root);
        Iterations(root);
        ParallelAndCleanup(root);
        InspectionSelection(root);
        PowerChecks(root);
        TimingChecks(root);
        ControlChecks(root);
        RuleChecks(root);
        QualityChecks(root);
        RideChecks(root);
        EvidenceChecks(root);
        MeasurementChecks(root);
        PcsReports(root);
        PcsBulk(root);
        if (args.Contains("--sample")) PcsDelivery(root);
        if (args.Contains("--matrix")) PcsMatrix(root);
        if (!args.Contains("--model-only"))
        {
            CalculatorUi(root);
            SelectionUi(root, args);
            PcsRunner(root, args);
        }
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

    private static void Iterations(string root)
    {
        var p = new VisualProject("Loops", [
            new("group", BlockKind.Group, "复测流程"),
            new("outer", BlockKind.Repeat, "外层", "group", Value: 2, Unit: "次"),
            new("i", BlockKind.Repeat, "轮次", "outer", Value: 6, Unit: "次"),
            new("skip", BlockKind.IfInside, "跳过 2 和 3", "i", "i", Low: 2, High: 3, Unit: "次"),
            new("next", BlockKind.Continue, "下一轮", "skip"),
            new("stop", BlockKind.IfOutside, "超过 5", "i", "i", Low: 1, High: 5, Unit: "次"),
            new("leave", BlockKind.Break, "退出", "stop"),
            new("out", BlockKind.Report, "实际轮次", "i", "i", Unit: "次"),
            new("call", BlockKind.Call, "复测", Input: "group")
        ]);
        var values = ScriptBench.Readings(Simulate(root, p)).Select(r => r.Value);
        Check(values.SequenceEqual(Enumerable.Repeat(new double[] { 1,4,5 }, 4).SelectMany(v => v)), "nested jumps and calls");
        Reject(() => (p with { Blocks = [p.Blocks[0], p.Blocks[^1] with { Parent = "group" }] }).Validate());
        Reject(() => (p with { Blocks = [..p.Blocks, new("x", BlockKind.Report, "逃逸", Input: "i", Unit: "次")] }).Validate());
        Reject(() => VisualRun.CheckParameters(p.Blocks[2] with { Value = 1.2 }));
        Reject(() => VisualRun.Check(p with { Blocks = [..p.Blocks, new("x", BlockKind.Continue, "跳转")] }));
    }

    private static void ParallelAndCleanup(string root)
    {
        Block group = new("par", BlockKind.Parallel, "并行");
        Block first = new("a", BlockKind.Constant, "输入", "par", Value: 2, Unit: "V");
        Block second = new("b", BlockKind.Constant, "输入", "par", Value: 3, Unit: "V");
        Block cleanup = new("final", BlockKind.Cleanup, "收尾");
        Block reset = new("reset", BlockKind.Load, "清除负载", "final", Unit: "A");
        var p = new VisualProject("Parallel", [new("init", BlockKind.Read, "电压", Unit: "V"), group, first, second,
            new("r", BlockKind.Report, "记录", Input: "init", Unit: "V"), cleanup, reset]) { TimeoutMinutes = 90 };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int count = 0;
        async Task Observe(NodeEvent e, CancellationToken token)
        {
            if (!e.Before || e.Block.Parent != "par") return;
            if (Interlocked.Increment(ref count) == 2) entered.TrySetResult();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3), token);
        }
        var run = VisualRun.Execute(root, p, [new("A", "SIM-A")], default, observe: Observe).Result.Results.Single();
        Check(run.State == TestRunState.Completed && count == 2 && run.Steps.Last().Outputs["node"].Text == "reset", "parallel execution " + string.Join(" ", run.Errors));
        Reject(() => VisualRun.Check(p with { Blocks = [..p.Blocks[..3], second with { Kind = BlockKind.Note, Input = "a" }, ..p.Blocks[4..]] }));
        Reject(() => VisualRun.Check(p with { Blocks = [..p.Blocks[..^1], reset with { Kind = BlockKind.Note, Input = "init" }] }));
        Reject(() => VisualRun.Check(p with { TimeoutMinutes = 0 }));
        VisualRun.Check(p with { Blocks = [new("wait", BlockKind.Wait, "持续", Value: 600000), ..p.Blocks] });
        var error = p with { Blocks = [p.Blocks[0], new("zero", BlockKind.Constant, "零", Unit: "V"),
            new Block("x", BlockKind.Divide, "商", Input: "init", Unit: "1") { InputB = "zero" }, ..p.Blocks[4..]] };
        var failed = Simulate(root, error);
        Check(failed.State == TestRunState.Error && failed.Steps.Last().Outputs["node"].Text == "reset", "error cleanup");
        using var cancel = new CancellationTokenSource();
        var stopped = VisualRun.Execute(root, p, [new("A", "SIM-A")], cancel.Token, observe: (e, _) =>
        {
            if (e.Before && e.Block.Id == "init") cancel.Cancel();
            return Task.CompletedTask;
        }).Result.Results.Single();
        Check(stopped.State == TestRunState.Cancelled && stopped.Steps.Last().Outputs["node"].Text == "reset", "cancel cleanup");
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

    private static void InspectionSelection(string root)
    {
        var p = new PcsPlan();
        Check(PcsCatalog.All.Select(i => i.Number).SequenceEqual(Enumerable.Range(1, 60)), "catalog IDs");
        Check(p.Listed.Count() == 56 && p.DcPoints.SequenceEqual([900d,750,600]), "hybrid selection");
        foreach (string mode in PcsCatalog.Modes)
        {
            var plan = p with { Mode = mode };
            Check((plan with { Factory = true }).Listed.Select(i => i.Number).SequenceEqual([1,3,6,11,38,39,41]),
                "factory list " + mode);
            Check(plan.Listed.Count() == (mode == "并网型" ? 52 : mode == "离网型" ? 41 : 56), "type list " + mode + " " + plan.Listed.Count());
        }
        var project = VisualExamples.LoadSweep() with { Pcs = p };
        string path = Path.Combine(root, "pcs.atevis");
        project.Save(path);
        Check(VisualProject.Read(path).Digest() == project.Digest(), "plan persistence");
        Reject(() => (project with { Pcs = p with { Category = "A3" } }).Validate());
        Reject(() => (project with { Pcs = p with { MinDcV = p.MaxDcV } }).Validate());
        var all = p.Create("All", PcsCatalog.All.Select(i => i.Number));
        var image = RunPackage.Open(RunPackage.Publish(root, all));
        var batch = VisualRun.Execute(root, image.Visual!, [new("A", "SIM-A")], default).GetAwaiter().GetResult();
        var result = batch.Results.Single();
        Check(result.State == TestRunState.Completed && result.Verdict == TestVerdict.Indeterminate &&
            ScriptBench.Rows(result).Length == 60 && ScriptBench.Describe(result).Any(s => s.Contains("13.3")),
            "all inspections waiting for data " + result.Verdict + " " + string.Join(" ", result.Errors));
        string html = File.ReadAllText(Path.Combine(batch.Directory, "reports", "A", "summary.html"));
        Check(html.Contains("待复核") && html.Contains("8.1.11") && !html.Contains("本页合格"), "pending reports");
        Reject(() => (all with { Pcs = null }).Validate());
        Reject(() => (all with { Blocks = [all.Blocks[0] with { Values = "100" }] }).Validate());
        var mixed = all with { Blocks = [..project.Blocks, all.Blocks[0]] };
        Check(Simulate(root, mixed).Verdict == TestVerdict.Indeterminate, "pending must not pass");
    }
}
