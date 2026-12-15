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
            Check(model.ScriptOutput.Contains("input.nested.v.1 = 2"), "watch result");
            ui.Capture("studio-watches");
            ui.Session.PressKey(Key.F11);
            Paused("lib/scale.js", 2);
            ui.Session.PressKey(Key.F11, KeyModifiers.Shift);
            Paused("driver.js", 8);
            ui.Session.PressKey(Key.F10);
            Paused("driver.js", 9);
            ui.Session.PressKey(Key.F5);
            ui.Wait();
            Check(model.ScriptStatus.Contains("Pass"), model.ScriptStatus);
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
        Console.WriteLine("Multiple breakpoints, conditions, watches, stepping, restart, cancel and resource reuse verified.");
    }
}
