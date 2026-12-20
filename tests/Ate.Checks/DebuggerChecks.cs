using System.Diagnostics;
using Ate;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

internal static class DebuggerChecks
{
    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException("Debugger: " + message);
    }

    private static ScriptProject Project => new ScriptProject("""
        const scale = require("lib/scale.js");
        function exchange(command, arg, station) {
            let touched = 0;
            const input = {raw:arg, nested:{v:[1,2]}, get trap(){ ++touched; return -1; }};
            input.self = input;
            const hidden = new Proxy({}, {getOwnPropertyDescriptor(){ ++touched; }, ownKeys(){ ++touched; return []; }});
            const value = scale(input);
            const answer = scale({raw:value});
            return answer + touched;
        }
        """, """
        function evaluate(item, raw) {
            return raw;
        }
        """, """
        function* flow(station) {
            for (let i = 0; i <= 1; ++i) {
                yield test("x" + i, "read", i, "id", "V", i * 4, i * 4);
            }
        }
        """).AddFile("lib/scale.js", """
        module.exports = function double(input) {
            const gain = 2;
            return input.raw * gain;
        };
        """);

    internal static void Run(string root, string output, string[] args)
    {
        static void Invalid(DebugPlan plan)
        {
            try { _ = new ScriptDebugger(Project, plan); }
            catch (InvalidDataException) { return; }
            throw new Exception("Invalid debug configuration accepted.");
        }
        Invalid(new([new("flow.js", 2), new("flow.js", 2)], []));
        Invalid(new([new("lab.json", 1)], []));
        Invalid(new([new("driver.js", 50)], []));
        Invalid(new([new("items.js", 1)], Enumerable.Repeat("x", 17).ToArray()));
        Invalid(new([new("items.js", 1, new string('x', 257))], []));
        var list = new List<ScriptPause>();
        DebugPlan plan = new([new("driver.js", 7, "input.raw == 1"), new("flow.js", 3, "i == 1"),
                new("driver.js", 9, "answer < 0"), new("items.js", 2, "raw == 4")],
            ["input.raw * 2", "input.nested.v.1", "input.trap", "hidden.any", "input", "missing", "input.raw = 42"]);
        var debug = new DebugPoint(plan, (pause, _) =>
        {
            list.Add(pause);
            Console.WriteLine($"{pause.File}:{pause.Line} {pause.Reason} depth={pause.Depth} {pause.Stack}");
            if (pause.File == "driver.js" && pause.Line == 7) Console.WriteLine(string.Join("\n", pause.Watches));
            Check(list.Count <= 12, "pause loop");
            return Task.FromResult(list.Count switch
            {
                2 => DebugAction.Into, 3 => DebugAction.Out, 4 => DebugAction.Over, _ => DebugAction.Resume
            });
        });
        var run = ScriptBench.RunAsync(root, Project, "A", "DEBUG", debug: debug).GetAwaiter().GetResult();
        Check(run.Result.Verdict == TestVerdict.Pass && run.Result.Steps.Count == 2,
            "side effect or execution error " + string.Join(" ", ScriptBench.Describe(run.Result)));
        Check(list.Select(p => $"{p.File}:{p.Line}").SequenceEqual(["flow.js:3", "driver.js:7",
            "lib/scale.js:2", "driver.js:8", "driver.js:9", "items.js:2"]), "locations");
        Check(list[2].Stack.Contains("double") && list[2].Depth > list[3].Depth, "step out");
        Check(list[2].Frames is [{ Function: "double", File: "lib/scale.js", Line: 2 },
            { Function: "exchange", File: "driver.js", Line: 7 }] &&
            list[1].WatchTypes.SequenceEqual(["number", "number", "错误", "错误", "object", "错误", "错误"]),
            "worker frame and watch types");
        var watches = list[1].Watches;
        Check(watches[0] == "2" && watches[1] == "2" && watches[2].StartsWith("⚠") &&
              watches[3].StartsWith("⚠") && watches[4].Contains("[访问器]") &&
              watches[5].Contains("未定义") && watches[6].StartsWith("⚠"), "watch expressions");

        list.Clear();
        var into = new DebugPoint(new([new("driver.js", 7, "arg == 0"), new("lib/scale.js", 2, "input.raw == 0"),
            new("items.js", 2, "raw + 1")], []), (pause, _) =>
        {
            list.Add(pause);
            return Task.FromResult(list.Count == 1 ? DebugAction.Over : DebugAction.Resume);
        });
        run = ScriptBench.RunAsync(root, Project, "A", "DEBUG2", debug: into).GetAwaiter().GetResult();
        Check(run.Result.Verdict == TestVerdict.Pass && list.Count == 5 && list[1].File == "lib/scale.js" &&
            list.Count(p => p.Reason.Contains("条件错误")) == 2, "breakpoint priority and diagnostics");

        list.Clear();
        var yields = new DebugPoint("flow.js", 3, (pause, _) => { list.Add(pause); return Task.FromResult(false); });
        run = ScriptBench.RunAsync(root, Project, "A", "YIELDS", debug: yields).GetAwaiter().GetResult();
        Check(list.Count == 2 && list[0].Variables.Contains("i = 0") && list[1].Variables.Contains("i = 1"),
            "resume must not duplicate a yield or drop a loop iteration: " + string.Join(" / ", list.Select(x => x.Variables)));
        var studio = Path.Combine(root, "ui");
        Project.Create(Path.Combine(studio, "projects", "LoadSweep"));
        File.WriteAllText(Path.Combine(studio, "studio.json"), """{"Project":"LoadSweep","Document":0,"BreakLine":"7"}""");
        using (var ui = new StudioFixture(studio, output, args, false, 1920, 1080))
        {
            var model = ui.Model;
            var editor = ui.Shell.Find<ScriptEditor>("Source0");
            Check(model.ActiveFile == 0 && model.BreakLine == "7", "old workspace");
            editor.SelectLine(7);
            ui.Session.PressKey(Key.F9);
            editor.SelectLine(9);
            ui.Session.PressKey(Key.F9);
            ui.Session.PressKey(Key.B, KeyModifiers.Ctrl | KeyModifiers.Alt);
            ui.Session.WaitForIdle();
            var page = ui.Page("DebugTable");
            Check(model.Markers(0).SequenceEqual([7, 9]), "same file points");
            ui.Fill("Condition", "arg > 5", page);
            ui.Click("SetPoint", page);
            ui.Fill("PointLine", "7", page);
            ui.Fill("Condition", "arg == 1", page);
            ui.Click("SetPoint", page);
            ui.Fill("WatchInput", "input.nested.v.1", page);
            ui.Click("AddWatch", page);
            Check(model.DebugRows.Length == 3 && model.DebugRows[0].Expression == "arg == 1", model.ScriptStatus);
            ui.Capture("studio-breakpoints");
            void Paused(string file, int line)
            {
                ui.Wait(() => model.Busy && !model.ScriptPaused);
                Check(model.ScriptPaused && model.DocumentName == file && model.LastPause?.Line == line,
                    $"expected {file}:{line}, got {model.ScriptStatus} {model.ScriptOutput}");
            }
            ui.Session.PressKey(Key.F5);
            Paused("driver.js", 7);
            var inspector = ui.Page("Inspection");
            var frames = inspector.Find<ListView<int>>("Frames");
            var values = inspector.Find<DataGrid<int>>("Values");
            var detail = inspector.Find<TextBox>("DetailText");
            Check(frames.IsEffectivelyVisible && values.IsEffectivelyVisible && frames.SelectedIndex == 0 &&
                model.StackRows is [{ Function: "exchange", Location: "driver.js:7", Current:true }] &&
                values.Bounds.Height >= values.HeaderHeight + values.ItemHeight * 4, "pause viewport");
            Check(model.InspectionRows[0] is { Name: "input.nested.v.1", Type: "number", Value: "2" } &&
                model.InspectionRows.Any(row => row is { Name:"input", Type:"object", Source:"局部" }) &&
                !model.ScriptOutput.Contains("input.nested.v.1"), "structured pause and separate log");
            ui.Capture("studio-watches");
            Check(values.Context!.TryFocus(values), "focus variables");
            values.SelectedKey = model.InspectionRows.Single(v => v.Name == "input").Id;
            ui.Session.PressKey(Key.Enter);
            ui.Session.WaitForIdle();
            Check(detail.IsEffectivelyVisible && detail.IsReadOnly && detail.IsFocused &&
                detail.Text.Contains("trap: [访问器]"), "read-only object preview");
            ui.Session.PressKey(Key.Escape);
            ui.Session.WaitForIdle();
            Check(!detail.IsEffectivelyVisible && detail.Text == "" && values.IsFocused, "return to variables");
            ui.Session.PressKey(Key.F11);
            Paused("lib/scale.js", 2);
            Check(model.StackRows.Length == 2 && model.PausedFunction == "double" &&
                frames.Context!.TryFocus(frames), "function scope");
            ui.Session.PressKey(Key.Down);
            ui.Session.PressKey(Key.Enter);
            ui.Session.WaitForIdle();
            Check(model.SelectedFrame == 2 && model.DocumentName == "driver.js" && editor.ActiveLine == 7 &&
                model.LastPause is { File:"lib/scale.js", Line:2 } && model.PausedFunction == "double" &&
                model.InspectionRows.All(v => v.Name != "touched"), "caller navigation changed the current frame");
            ui.Capture("studio-caller");
            Check(frames.Context!.TryFocus(frames), "refocus stack");
            ui.Session.PressKey(Key.Home);
            ui.Session.WaitForIdle();
            Check(model.SelectedFrame == 1, "select current stack frame");
            ui.Click("LocateFrameKey", inspector);
            Check(model.DocumentName == "lib/scale.js", $"touch return to current frame {model.DocumentName} {model.ScriptStatus}");
            ui.Session.PressKey(Key.F11, KeyModifiers.Shift);
            Paused("driver.js", 8);
            ui.Session.PressKey(Key.F10);
            Paused("driver.js", 9);
            ui.Session.PressKey(Key.F5);
            ui.Wait();
            Check(model.ScriptStatus.Contains("Pass") && model.StackRows.Length == 0 && model.InspectionRows.Length == 0 &&
                model.LastPause == null && !values.IsEffectivelyVisible && ui.Shell.Find<Button>("LocateKey").IsEffectivelyVisible,
                "completion returns to output " + model.ScriptStatus);
        }
        using (var ui = new StudioFixture(studio, output, args, false, 1280, 720))
        {
            var model = ui.Model;
            Check(model.Markers(0).SequenceEqual([7, 9]) && model.DebugRows[2].Expression == "input.nested.v.1", "restore");
            ui.Click("DebugKey");
            ui.Wait(() => model.Busy && !model.ScriptPaused);
            Check(model.LastPause is { Line: 7 } && VirtualLease.InUse > 0, "pause with lease");
            var elapsed = Stopwatch.StartNew();
            ui.Click("StopKey");
            ui.Wait();
            Check(!model.ScriptPaused && elapsed.Elapsed.TotalSeconds < 3 && VirtualLease.InUse == 0 && BenchReservation.InUse == 0, "cancel and cleanup");
            Console.WriteLine($"Stop and release while paused: {elapsed.ElapsedMilliseconds} ms");
            ui.Click("RunKey");
            ui.Wait();
            Check(model.ScriptStatus.Contains("Pass") && VirtualLease.InUse == 0 && BenchReservation.InUse == 0, "reuse");
        }
        using (var ui = new StudioFixture(studio, output, args, false, 900, 600))
        {
            var panel = ui.Page("Inspection");
            var frames = panel.Find<ListView<int>>("Frames");
            var values = panel.Find<DataGrid<int>>("Values");
            Check(ui.Workspace.HideAsync("inspection").Result.Succeeded, "hide inspection");
            ui.Session.PressKey(Key.F5);
            ui.Wait(() => ui.Model.Busy && !ui.Model.ScriptPaused);
            Check(ui.Model.ScriptPaused && values.IsEffectivelyVisible && !frames.IsEffectivelyVisible &&
                values.Bounds.Height >= values.HeaderHeight + values.ItemHeight, "narrow variables");
            ui.Capture("studio-watches-compact");
            ui.Click("SwitchPane", panel);
            Check(frames.IsEffectivelyVisible && !values.IsEffectivelyVisible, "narrow call stack");
            ui.Click("LocateFrameKey", panel);
            Check(ui.Model.DocumentName == "driver.js" && ui.Model.LastPause?.Line == 7, "narrow location");
            ui.Click("SwitchPane", panel);
            ui.Session.PressKey(Key.F5, KeyModifiers.Shift);
            ui.Wait();
            Check(!ui.Model.ScriptPaused && ui.Model.InspectionRows.Length == 0 && ui.Model.StackRows.Length == 0 &&
                VirtualLease.InUse == 0, "stop clears inspection");
        }
        Console.WriteLine("Multiple breakpoints, typed watches, caller navigation, compact layout, stepping, restart, cancel and resource reuse verified.");
    }
}
