using Ate.Visual;
using Ate;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }
    static void Reject(Action action)
    {
        try { action(); } catch (InvalidDataException) { return; }
        throw new Exception("invalid project accepted");
    }
    public static void Run(string root, string[] args)
    {
        var p = new VisualProject("Blank", []);
        string path = Path.Combine(root, "sample.atevis");
        p.Save(path);
        Check(VisualProject.Read(path).Digest() == p.Digest(), "draft roundtrip");
        var a = new Block("a", BlockKind.Group, "group");
        var b = new Block("b", BlockKind.Read, "read", "a");
        Reject(() => (p with { Blocks = [a, a] }).Validate());
        Reject(() => (p with { Blocks = [a with { Parent = "a" }] }).Validate());
        Reject(() => (p with { Blocks = [a, b, new("c", BlockKind.Check, "check", Input: "b")] }).Validate());
        p = p with { Blocks = [new("v", BlockKind.Read, "读数", Unit: "V"), new("c", BlockKind.Check, "判定", Input: "v", Low: 4.95, High: 5.05, Unit: "V")] };
        var batch = VisualRun.Execute(root, p, [new("A", "SIM-A")], default).GetAwaiter().GetResult();
        var result = batch.Results.Single();
        Check(result.Simulation && result.Verdict == TestVerdict.Pass && result.EvidenceComplete && result.Steps.Count == 2, "native result " + result.State + string.Join(" ",result.Errors));
        Check(new RunArchive(root).ReadAsync(new(batch.Id, result.StationRunId)).Result.ReportVerified, "native report");
        string package = RunPackage.Publish(root, p);
        var image = RunPackage.Open(package);
        Check(image.Version == 1 && image.Digest == p.Digest() && RunPackage.Open(RunPackage.Publish(root, p)).Version == 2, "frozen versions");
        File.WriteAllText(package, File.ReadAllText(package).Replace("Blank", "Altered"));
        Reject(() => RunPackage.Open(package));
        var inputs = "ABCD".Select(c => new StationInput(c.ToString(), "SIM-" + c)).ToArray();
        var frozen = image.RunAsync(root, inputs, default).Result;
        Check(frozen.Results.Count == 4 && frozen.Results.All(r => r.Simulation && r.EvidenceComplete && r.Verdict == TestVerdict.Pass), "independent snapshot");
        File.WriteAllText(Path.Combine(frozen.Directory, "source.atevis"), "{}");
        Check(!new RunArchive(root).ReadAsync(new(frozen.Id, frozen.Results[0].StationRunId)).Result.IntegrityVerified, "archive tamper");
        var sweep = VisualExamples.LoadSweep();
        var outside = new Block("outside", BlockKind.Load, "外部", Unit: "A");
        Check(Signals.Candidates(sweep, outside).Length == 0, "loop variable escaped");
        Reject(() => (sweep with { Blocks = [..sweep.Blocks, outside with { Input = "amps" }] }).Validate());
        Reject(() => VisualRun.Check(p with { Blocks = [p.Blocks[0] with { Disabled = true }, p.Blocks[1]] }));
        var noReview = sweep with { Blocks = sweep.Blocks.Select(b => b.Id == "fail" ? b with { Disabled = true } : b).ToArray() };
        var noReviewRun = VisualRun.Execute(root, noReview, [inputs[3]], default).Result.Results.Single();
        Check(noReviewRun.Verdict == TestVerdict.Fail && noReviewRun.Steps.All(s =>
            s.Outputs.GetValueOrDefault("node")?.Text is not ("verify" or "leave" or "fail")), "disabled branch");
        var scan = VisualRun.Execute(root, sweep, inputs, default).Result;
        foreach (var r in scan.Results)
        {
            var m = Ate.Scripts.ScriptBench.Measurements(r);
            bool fault = r.StationId == "D";
            Check(r.EvidenceComplete && r.Verdict == (fault ? TestVerdict.Fail : TestVerdict.Pass) &&
                m.Length == 3 && Math.Abs(m[1].Value - (fault ? 4.92 : 4.995)) < 1e-8 &&
                Math.Abs(m[2].Value - (fault ? -1.6 : 4.98)) < 1e-8, "LoadSweep " + r.StationId + " " + string.Join(" ", r.Errors));
        }
        Reject(() => VisualRun.Check(p with { Blocks = [new("z", BlockKind.Break, "break")] }));
        Instrument meter = new("M1", "电压表", "CH1", "MEAS:VOLT?", Offset: .1, Port: "VOUT", Resource: "meter");
        var wired = p with { Devices = [meter], Blocks = [p.Blocks[0] with { Device = "M1" }, p.Blocks[1]] };
        Reject(() => (wired with { Devices = [meter with { Command = "CURR?" }] }).Validate());
        Reject(() => (wired with { Devices = [] }).Validate());
        try
        {
            (wired with { Devices = [meter, meter with { Id = "M2" }] }).Validate();
            throw new Exception("duplicate channel");
        }
        catch (InvalidDataException ex)
        {
            Check(ex.Message.Contains("M1") && ex.Message.Contains("M2") && ex.Message.Contains("CH1"), "resource conflict");
        }
        var csv = meter with { Channel = "CH2", Command = SimDriver.ChannelCommand(meter.Kind),
            Link = new("CRLF", "通道,数值,单位") };
        var exchange = SimDriver.Exchange(csv, 4.75);
        Check(exchange.Request == "MEAS:VOLT:DC? (@2)\r\n" && exchange.Response == "CH2,4.75,V\r\n" &&
            exchange.Value == 4.85, "simulated command");
        Reject(() => SimDriver.Parse(csv, "CH1,5,V"));
        Reject(() => SimDriver.Parse(csv, "CH2,5,A"));
        Reject(() => SimDriver.Parse(csv, "CH2,NaN,V"));
        var delayed = csv with { Link = new(DelayMs: 2, TimeoutMs: 1) };
        var timed = VisualRun.Execute(root, wired with { Devices = [delayed] }, [inputs[0]], default).Result.Results.Single();
        Check(timed.State == TestRunState.Error && timed.Errors.Any(e => e.Contains("超时")), "simulation timeout");
        var reader = RunPackage.Open(RunPackage.Publish(root, wired with { Devices = [csv] }));
        Check(reader.Visual!.Devices.Single() == csv, "instrument link roundtrip");
        Check(VisualRun.Execute(root, wired, [inputs[0]], default).Result.Results.Single().Verdict == TestVerdict.Fail, "meter offset");
        Reject(() => VisualRun.Check(wired with { Devices = [meter with { Port = "" }] }));
        Reject(() => VisualRun.Check(wired with { Devices = [meter with { Port = "LOAD" }] }));
        var grounded = wired with { Devices = [meter with { Offset = 0, Port = "GND" }] };
        Check(Ate.Scripts.ScriptBench.Measurements(VisualRun.Execute(root, grounded, [inputs[0]], default).Result.Results.Single())[0].Value == 0, "rewired meter");
        Spec limits = new("output", "V", 4.95, 5.05);
        var rated = p with { Specs = [limits, limits with { Model = "DC5", High = 5 }],
            Blocks = [p.Blocks[0], p.Blocks[1] with { Spec = "output" }] };
        Reject(() => (rated with { Specs = [limits with { Low = 6 }] }).Validate());
        Reject(() => (rated with { Specs = [limits with { Unit = "A" }] }).Validate());
        Reject(() => Ate.Components.ComponentAuthor.Extract(rated, [rated.Blocks[1].Id], "spec", 1, "check", "检查"));
        var fixedPlan = RunPackage.Open(RunPackage.Publish(root, rated));
        rated.Specs[1] = limits with { High = 6, Model = "DC5" };
        Check(fixedPlan.RunAsync(root, inputs, default).Result.Results.First().Verdict == TestVerdict.Fail &&
            VisualRun.Execute(root, rated, [inputs[0]], default).Result.Results.Single().Verdict == TestVerdict.Pass, "frozen model limits");
        var signals = new VisualProject("Signal", [
            new("wave", BlockKind.Capture, "模拟信号", Value: 2, Unit: "V"),
            new("avg", BlockKind.Filter, "滤波", Input: "wave", Unit: "V"),
            new("freq", BlockKind.Spectrum, "频谱", Input: "avg", Unit: "Hz"),
            new("rms", BlockKind.Rms, "有效值", Input: "wave", Unit: "V"),
            new("span", BlockKind.Span, "峰峰值", Input: "wave", Unit: "V"),
            new("c", BlockKind.Check, "频率判定", Input: "freq", Unit: "Hz", Low: 4, High: 4)]);
        var values = VisualRun.Execute(root, signals, [inputs[0]], default).Result.Results.Single();
        Check(values.Verdict == TestVerdict.Pass && Math.Abs(values.Steps[3].Outputs["value"].Number - Math.Sqrt(2)) < 1e-8
            && values.Steps[4].Outputs["value"].Number == 4, "signal calibration");
        var twice = signals with { Blocks = [new("loop", BlockKind.Repeat, "采集两次", Value: 2),
            ..signals.Blocks.Select(x => x with { Parent = "loop" })] };
        var captured = VisualRun.Execute(root, twice, [inputs[0]], default).Result;
        var captureKey = new RunKey(captured.Id, captured.Results.Single().StationRunId);
        var reopened = new RunArchive(root).ReadAsync(captureKey).Result;
        var original = Signals.Wave(signals, signals.Blocks[0]);
        Check(reopened.IntegrityVerified && reopened.Traces.Length == 2 &&
            reopened.Traces.Select(t => t.Source).Distinct().Count() == 2 &&
            reopened.Traces.All(t => t.Label == "模拟信号" && t.Channel == "wave" && t.Unit == "V" &&
                t.Run == captureKey.Run && t.Period == original.PeriodMs / 1000 && t.Samples.SequenceEqual(original.Values)),
            "visual capture round trip per invocation");
        var waveSeries = MeasurementBook.Read(reopened).Where(s => s.PeriodMs != null).ToArray();
        Check(waveSeries.Length == 2 && waveSeries[0].Invocation(0) != waveSeries[1].Invocation(0) &&
            waveSeries[0].Invocation(63) == waveSeries[0].Invocation(0) &&
            waveSeries[0].Position(63) == 63 * original.PeriodMs && waveSeries[0][5] == original.Values[5],
            "captured chart references its own invocation");
        File.WriteAllBytes(Path.Combine(captured.Directory, "data", "content", $"{reopened.Traces[1].Source:N}.bin"), [0]);
        var damaged = new RunArchive(root).ReadAsync(captureKey).Result;
        Check(!damaged.IntegrityVerified && damaged.Traces.Length == 0, "corrupt capture rejected");
        Reject(() => MeasurementBook.Read(damaged));
        var metrics = new[] { BlockKind.Mean, BlockKind.Minimum, BlockKind.Maximum, BlockKind.StdDev };
        var analyzed = signals with { Blocks = [..signals.Blocks, ..metrics.Select(kind =>
            new Block(kind.ToString(), kind, kind.ToString(), Input: "wave", Unit: "V"))] };
        var analyzedRun = VisualRun.Execute(root, analyzed, [inputs[0]], default).Result.Results.Single();
        var expectedMetrics = new[] { 0d, -2d, 2d, Math.Sqrt(2) };
        for (int i = 0; i < metrics.Length; ++i)
            Check(Math.Abs(analyzedRun.Steps[i + 6].Outputs["value"].Number - expectedMetrics[i]) < 1e-9, "metric " + metrics[i]);
        Reject(() => VisualRun.Check(signals with { Blocks = [signals.Blocks[0], signals.Blocks[^1] with { Input = "wave" }] }));
        var template = ReportTemplate.Default with { PageSize = 2, Title = "<test>" };
        var report = VisualRun.Execute(root, sweep with { Template = template }, [inputs[3]], default).Result;
        var key = new RunKey(report.Id, report.Results[0].StationRunId);
        var html = File.ReadAllText(Path.Combine(report.Directory, "reports", "D", "summary.html"));
        Check(html == HistoryReport.Build(template, key, new RunArchive(root).ReadAsync(key).Result).Html()
            && html.Contains("第 2 / 2 页") && html.Contains("&lt;test&gt;") && html.Contains("4.92"), "report snapshot");
        Block js = new("js", BlockKind.Script, "扩展", Input: "v", Unit: "V", Code: "input * 2");
        VisualProject Script(string code) => p with
        {
            Blocks = [p.Blocks[0], js with { Code = code }, p.Blocks[1] with { Input = "js", Low = 10, High = 11 }]
        };
        var extension = VisualRun.Execute(root, Script(js.Code), [inputs[0]], default).Result.Results.Single();
        Check(extension.Verdict == TestVerdict.Pass && extension.Steps[1].Outputs["value"].Number == 10.02, "JS extension");
        var invalid = RunPackage.Open(RunPackage.Publish(root, Script("NaN")));
        Check(invalid.Visual != null && VisualRun.Execute(root, invalid.Visual, [inputs[0]], default).Result.Results.Single().State == TestRunState.Error, "worker error");
        var dashboardPackage = Workspace(root, args);
        CheckDashboard(root, dashboardPackage);
        CheckFavorites(root);
        if (!args.Contains("--workspace-only")) Acceptance(root, args).GetAwaiter().GetResult();
        Console.WriteLine("Visual checks passed");
    }
}
