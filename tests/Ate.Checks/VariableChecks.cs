using System.Diagnostics;
using Ate;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

internal static class VariableChecks
{
    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action, string text)
    {
        try { action(); }
        catch (InvalidDataException ex) when (ex.Message.Contains(text)) { return; }
        throw new InvalidOperationException("Expected " + text);
    }

    public static void Run(string root, string output, string[] args)
    {
        var demo = Templates.Demo();
        var standard = new VariableDefinition("gain", "number", "project", "1 / 4");
        var defs = new VariableDefinition[]
        {
            new("setPoint", "number", "station", "stationIndex * gain + offset"),
            new("offset", "number", "station", "serial == \"SECOND-D\" ? 0.5 : 0"),
            standard, new("tag", "text", "station", "station + \"-\" + serial"),
            new("sample", "boolean", "group:main", "station != \"C\" && nominal >= 1"),
            new("level", "number", "group:setup", "setPoint"),
            new("level", "number", "group:cleanup", "0")
        };
        var lab = demo with
        {
            Variables = defs, FaultStation = "",
            Sequence = [demo.Sequence[0] with { Bindings = new("level","level","level") },
                demo.Sequence[1] with { Bindings = new(Low:"nominal - 0.1", High:"nominal + 0.1") },
                demo.Sequence[2] with { Bindings = new(Enabled:"sample") },
                demo.Sequence[3] with { Bindings = new("level") }]
        };
        var frame = new VariableFrame(LabPlan.Parse(lab.Text()), "D", "SECOND-D");
        Check((double)frame.At("group:setup")["level"] == 1.5 && (double)frame.At("group:cleanup")["level"] == 0 &&
            (string)frame.At("station")["tag"] == "D-SECOND-D", "scopes");
        Check((double)frame.Preview("station", "-2 + 4 * 3 - (1 + 2) + 1e-3") == 7.001, "precedence");
        Check((bool)frame.Preview("station", "true || 1/0 == 2") &&
            (double)frame.Preview("station", "false ? 1/0 : 3") == 3, "short circuit");
        Reject(() => frame.Preview("project", "serial"), "未定义");
        Reject(() => frame.Preview("station", "true ? 1 : false"), "类型");
        Reject(() => frame.Preview("station", "false && missing"), "未定义");
        Reject(() => frame.Preview("station", "true || 3 && false"), "类型");
        Reject(() => frame.Preview("station", "1 / 0"), "有限");
        Reject(() => frame.Preview("station", "1e500"), "有限");
        Reject(() => frame.Preview("station", "gain("), "运算符");
        Reject(() => frame.Preview("station", new string('!', 35) + "true"), "嵌套");
        Reject(() => frame.Preview("station", new string('x', 257)), "256");
        Reject(() => (lab with { Variables = [.. defs, standard] }).Validate(), "重复");
        Reject(() => (lab with { Variables = [.. defs, standard with { Scope = "group:main" }] }).Validate(), "遮蔽");
        Reject(() => (lab with { Variables = [standard with { Name = "serial" }] }).Validate(), "遮蔽");
        Reject(() => (lab with { Variables = [standard with { Expression = "gain" }] }).Validate(), "循环");
        Reject(() => (lab with { Variables = [standard with { Expression = "missing" }] }).Validate(), "未定义");
        Reject(() => (lab with { Variables = [standard with { Expression = "true" }] }).Validate(), "类型");
        Reject(() => (lab with { Sequence = [demo.Sequence[0] with { Bindings = new("stationIndex") },
            demo.Sequence[1], demo.Sequence[3]] }).Validate(), "工位 D");
        var full = demo with
        {
            Variables = Enumerable.Range(0, 64).Select(i => standard with { Name = $"v{i}" }).ToArray(),
            Sequence = Enumerable.Range(0, 64).Select(i => demo.Sequence[0] with { Bindings = new($"v{i}") }).ToArray()
        };
        var text = full.Text();
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 100; i++) LabPlan.Parse(text);
        Check(watch.Elapsed.TotalSeconds < 5, "variable validation budget");
        Console.WriteLine($"100 variable tables (64 definitions/64 bindings) in {watch.ElapsedMilliseconds} ms");

        using (var f = new StudioFixture(Path.Combine(root, "studio"), output, args))
        {
            var vm = f.Model;
            f.Session.PressKey(Key.V, KeyModifiers.Ctrl | KeyModifiers.Alt);
            f.Session.WaitForIdle();
            var page = f.Page("VariablesView");
            void Click(string button) => f.Click(button, page);
            void Fill(string input, string value) => f.Fill(input, value, page);
            Fill("NameInput", "offset");
            Fill("ScopeInput", "station");
            Fill("ExpressionInput", "stationIndex * 0.25");
            Click("PreviewKey");
            Check(vm.VariableInfo.Contains("0.25"), vm.ScriptStatus);
            Click("AddKey");
            Check(vm.ScriptDirty && vm.VariableRows.Single().Value == "0.25", vm.ScriptStatus);
            Fill("ExpressionInput", "missing + 1");
            Click("EditKey");
            Check(vm.ScriptStatus.Contains("未定义") && vm.VariableRows.Single().Value == "0.25", vm.ScriptStatus);
            Fill("ExpressionInput", "stationIndex * 0.5");
            Click("EditKey");
            f.Click("TargetKey");
            Check(vm.VariableRows.Single().Value == "1", "preview target");
            f.Capture("variables");
            page.Find<TabControl>("Tabs").SelectedIndex = 1;
            f.Session.WaitForIdle();
            page.Find<DataGrid<int>>("Bindings").SelectedKey = 1;
            Fill("ArgInput", "offset");
            Fill("LowInput", "offset");
            Fill("HighInput", "offset");
            Fill("EnabledInput", "stationIndex");
            Click("BindKey");
            Check(vm.ScriptStatus.Contains("类型"), vm.ScriptStatus);
            Fill("EnabledInput", "stationIndex <= 4");
            Click("BindKey");
            var configured = vm.DocumentSource(3);
            Check(LabPlan.Parse(configured).Sequence[0].Bindings?.Argument == "offset", vm.ScriptStatus);
            f.Capture("bindings");
            page.Find<TabControl>("Tabs").SelectedIndex = 0;
            f.Session.WaitForIdle();
            Click("DeleteKey");
            Check(vm.ScriptStatus.Contains("未定义") && vm.DocumentSource(3) == configured, vm.ScriptStatus);
            f.Session.PressKey(Key.W, KeyModifiers.Ctrl);
            f.Session.WaitForIdle();
            Check(f.Workspace.Snapshot.ClosedItemIds.Contains("@variables") &&
                !f.Workspace.Snapshot.ClosedItemIds.Contains("driver.js"), "close variable tab");
            f.Session.PressKey(Key.V, KeyModifiers.Ctrl | KeyModifiers.Alt);
            f.Session.WaitForIdle();
            Check(!f.Workspace.Snapshot.ClosedItemIds.Contains("@variables"), "reopen variable tab");
            f.Click("SaveKey");
            f.Click("OpenKey");
            Check(vm.DocumentSource(3) == configured && !vm.ScriptDirty, vm.ScriptStatus);
        }

        var project = Templates.Laboratory(lab) with
        {
            Flow = """
                function* flow(station, serial) {
                    if (vars.tag !== station + "-" + serial || !Object.isFrozen(vars)) throw new Error("scope leak");
                    yield* recipe();
                }
                """
        };
        Publisher.Publish(root, "Variables", 0, project, default);
        var path = Path.Combine(root, "vars.atepkg");
        Publisher.Export(root, "Variables", 1, path);
        var image = RunPackage.Open(path);
        foreach (var lot in new[] { "FIRST", "SECOND" })
        {
            var stations = "ABCD".Select(id => new StationInput(id.ToString(), $"{lot}-{id}")).ToArray();
            var batch = image.RunAsync(Path.Combine(root, "run"), stations, default).GetAwaiter().GetResult();
            foreach (var run in batch.Results)
            {
                int index = run.StationId[0] - 'A' + 1;
                double expected = index * 0.25 + (index == 4 && lot == "SECOND" ? 0.5 : 0);
                Check(run.Verdict == TestVerdict.Pass && run.Steps.Count == (index == 3 ? 3 : 4) &&
                    run.Steps[0].Outputs["value"].Number == expected && run.Steps[^1].Outputs["value"].Number == 0,
                    string.Join(" ", ScriptBench.Describe(run)));
            }
        }
        Console.WriteLine("Typed variables, scope/condition diagnostics, editing and two four-station batches verified.");
    }
}
