using System.Diagnostics;
using Ate;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Charts;
using SimpleSharp.TestEngine;

internal static class NetworkChecks
{
    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException error) when (error.Message.Contains(reason)) { return; }
        throw new Exception("Expected " + reason);
    }

    private static void Near(double value, double reference) =>
        Check(Math.Abs(value - reference) < 1e-9, $"{value:G17} != {reference:G17}");

    public static void Run(string root, string output, string[] args)
    {
        var plan = Templates.Demo() with { FaultStation = "" };
        var diagram = SignalNetwork.Suggest(plan);
        var connected = diagram.Rewire("meter", "REF");
        var rc = connected with
        {
            TickMs = 10,
            Nodes = connected.Nodes.Select(p => p.Name == "REF" ? p with { Value = 12, ResponseMs = 10 } : p).ToArray()
        };
        void Invalid(SignalNetwork network, string reason) => Reject(() => (plan with { Network = network }).Validate(), reason);
        Invalid(diagram.Rewire("load", "meter"), "单位冲突");
        Invalid(diagram.Rewire("load", "missing"), "不存在");
        Invalid(diagram with { Cables = diagram.Cables[1..] }, "缺少接线");
        Invalid(diagram with { Nodes = [.. diagram.Nodes, new("bad", "V", "link", "bad")] }, "循环");
        Invalid(diagram with { Nodes = [.. diagram.Nodes, new("bad", "V", "link", "load")] }, "单位冲突");
        Invalid(diagram with { TickMs = 0 }, "时间步");
        Invalid(diagram with { Cables = [..diagram.Cables, diagram.Cables[0]] }, "重复接线");
        var duplicate = diagram.Rewire("meter", "scope");
        Invalid(duplicate with { Nodes = diagram.Nodes.Select(n => n.Name == "scope" ? n with { Mode = "drive" } : n).ToArray() }, "重复驱动");
        var added = new Route("extra", "measure", "OUT", "DMM", "V");
        var expanded = rc.ChangeRoute(null, added);
        expanded.Validate([.. plan.Routes, added]);
        expanded.ChangeRoute(added, null).Validate(plan.Routes);
        var network = new SignalModel(rc, plan.Routes, "A");
        double[] reference = [7.585446705942692, 10.375976601160648, 11.402555179585633];
        foreach (var value in reference) Near(network.Exchange("meter", 0, null), value);
        var timer = Stopwatch.StartNew();
        for (int i = 0; i < 10000; i++) network.Exchange("meter", 1, null);
        Check(timer.Elapsed.TotalSeconds < 2, "signal model speed");
        Console.WriteLine($"10,000 exchanges in {timer.ElapsedMilliseconds} ms");
        var link = diagram with
        {
            Nodes = diagram.Nodes.Select(n => n.Name == "meter" ? n with { Mode = "link", Source = "scope", Gain = 2, Offset = 1 }
                : n.Name == "scope" ? n with { Fault = "open", FaultStation = "C" } : n).ToArray()
        };
        var unit = new SignalModel(link, plan.Routes, "A");
        unit.Exchange("scope", 3, null);
        Near(unit.Exchange("meter", 0, null), 7);
        Reject(() => new SignalModel(link, plan.Routes, "C").Exchange("meter", 0, null), "开路");
        foreach (var fault in new[] { "stuck", "offset" })
        {
            var bad = diagram with { Nodes = diagram.Nodes.Select(n => n.Name == "scope"
                ? n with { Fault = fault, FaultStation = "D", FaultValue = 1.25 } : n).ToArray() };
            var readings = new double[] { 4, 6 };
            Near(new SignalModel(bad, plan.Routes, "D").Exchange("scope", 5, readings), fault == "stuck" ? 1.25 : 6.25);
            Near(readings[0], fault == "stuck" ? 1.25 : 5.25);
            Near(readings[1], fault == "stuck" ? 1.25 : 7.25);
        }

        string home = Path.Combine(root, "studio");
        using (var f = new StudioFixture(home, output, args))
        {
            var session = f.Session;
            var vm = f.Model;
            void Open()
            {
                session.PressKey(Key.L, KeyModifiers.Ctrl | KeyModifiers.Alt);
                session.WaitForIdle();
            }
            Open();
            var page = f.Page("NetworkView");
            var graph = page.Find<NodeGraph>("Diagram");
            void Click(string name) => f.Click(name, page);
            Point At(string id, float dx, float dy)
            {
                var camera = graph.CaptureViewState().RootCamera!.Value;
                var area = graph.WindowBounds;
                var p = graph.Data!.Find(id)!.Position;
                return new Point(area.X + area.Width / 2 + (p.X + dx - camera.Center.X) * camera.Zoom,
                    area.Y + area.Height / 2 + (p.Y + dy - camera.Center.Y) * camera.Zoom);
            }
            // SimpleSharp's default cards have 146-wide headers and 20-high port slots.
            Point Port(string id, string net)
            {
                var node = graph.Data!.Find(id)!;
                var port = node.Ports.Single(p => p.Id == net);
                int slot = node.Ports.TakeWhile(p => p != port).Count(p => p.IsOutput == port.IsOutput);
                return At(id, port.IsOutput ? 146 : 0, 38 + slot * 20);
            }
            void Drag(string from, string role)
            {
                var a = Port("DUT", from);
                var b = Port("device:" + role, role);
                session.Drag(a.X, a.Y, b.X, b.Y, steps: 10);
                session.WaitForIdle();
            }
            Check(graph.Data?.Edges.Count == 4 && graph.WindowBounds.Width > 300, "default graph");
            f.Capture("network-before");
            Drag("REF", "fixture");
            Check(!vm.ScriptDirty && vm.ScriptStatus.Contains("单位"), "invalid wire " + vm.ScriptStatus);
            Drag("REF", "meter");
            Check(vm.ScriptDirty && vm.Socket.Contains("meter → REF"), "drag " + vm.ScriptStatus + " " + vm.Socket);
            Click("EditKey");
            f.Fill("NetTickInput", "10", page);
            f.Fill("NetValueInput", "12", page);
            f.Fill("NetResponseInput", "10", page);
            f.Capture("network-properties");
            Click("ApplyKey");
            var head = At("device:meter", 80, 13);
            session.Drag(head.X, head.Y, head.X - 16, head.Y - 10);
            session.WaitForIdle();
            var draft = vm.DocumentSource(3);
            var saved = LabPlan.Parse(draft);
            Check(saved.Network?.Layout?.Length == 5 && saved.Network.TickMs == 10, "node move " + vm.ScriptStatus);
            f.Capture("network-connected");
            f.Click("SaveKey");
            f.Click("OpenKey");
            Open();
            Check(vm.DocumentSource(3) == draft && vm.Signals.Edges.Single(e => e.Id == "meter").From.PortId == "REF", "restore graph");
            Click("ResetKey");
            Check(LabPlan.Parse(vm.DocumentSource(3)).Network == null, "restore direct wiring");
            f.Click("UndoKey");
            Check(vm.DocumentSource(3) == draft, "undo wiring");
        }

        var source = ScriptProject.Read(Path.Combine(home, "projects", "VirtualLab"));
        using (var original = new ManualBench(Templates.Laboratory(plan), "A", default))
            Near(original.Read("meter", "read", 0, default).Value, 5);
        var interrupted = source with { Lab = (plan with { Network = link }).Text() };
        var faulted = ScriptBench.RunAsync(root, interrupted, "C", "OPEN").Result.Result;
        Check(faulted.State == TestRunState.Error && ScriptBench.Describe(faulted).Any(line => line.Contains("模拟开路")),
            "network isolation failure");
        using (var hand = new ManualBench(source, "A", default))
        {
            foreach (var v in reference) Near(hand.Read("meter", "read", 0, default).Value, v);
            hand.Reset(default);
            Near(hand.Read("meter", "read", 0, default).Value, reference[0]);
        }
        var script = source with
        {
            Flow = """
                function* flow(){
                    for(let n=0;n<3;n++) yield test("RC","meter.read",0,"identity","V",0,12);
                }
                """
        };
        Publisher.Publish(home, "RC", 0, script, default);
        var package = Path.Combine(root, "rc.atepkg");
        Publisher.Export(home, "RC", 1, package);
        Directory.Delete(home, true);
        var outputDir = Path.Combine(root, "results");
        if (args.Contains("--published"))
        {
            using var app = Process.Start(new ProcessStartInfo(Path.GetFullPath("build/managed/publish/Ate.Runner/release/Ate.Runner.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { "--run", package, outputDir, "RCA", "RCB", "RCC", "RCD" }
            })!;
            Check(app.WaitForExit(30000) && app.ExitCode == 0, "standalone RC");
        }
        else RunPackage.Open(package).RunAsync(outputDir, "ABCD".Select(s => new StationInput($"{s}", $"RC{s}")).ToArray(), default)
            .GetAwaiter().GetResult();
        var archive = new RunArchive(outputDir);
        var rows = archive.SearchAsync("RC").Result.Rows;
        Check(rows.Length == 4, "record count");
        foreach (var row in rows)
        {
            var result = archive.ReadAsync(row.Key).Result;
            Check(result.ReportVerified && row.Verdict == TestVerdict.Pass && result.Run.Steps.Count == 3, "record");
            for (int n = 0; n < 3; n++)
            {
                var values = result.Run.Steps[n].Outputs;
                Near(values["value"].Number, reference[n]);
                Check(values["signal"].Text == "REF", "terminal evidence");
            }
        }
        Console.WriteLine("Graph edits, dynamics, faults, manual and frozen four-station traces verified.");
    }
}
