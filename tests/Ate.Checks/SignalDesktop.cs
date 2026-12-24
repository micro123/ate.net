using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Ate;
using Ate.Controls;
using Ate.Desktop;
using Ate.Runner;
using Ate.Simulation;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    internal static void SignalDesktop(string root, string[] args)
    {
        bool capture = args.Contains("--capture");
        var gen = InstrumentProjectChecks.Generator();
        var initial = gen.Fields.ToArray();
        var scope = gen.Scope();
        Directory.CreateDirectory(root);

        static void Wait(TestSession ui, Func<bool> done, Func<string> details)
        {
            var clock = Stopwatch.StartNew();
            while (!done() && clock.Elapsed < TimeSpan.FromSeconds(60)) ui.Pump(10);
            ui.WaitForIdle();
            Check(done(), details());
        }
        void Connect(TestSession ui, EnvironmentEditor editor, bool both)
        {
            editor.SignalLink = _ => gen.Profile();
            var before = gen.Writes;
            editor.Connect(both ? "fixture" : "", "127.0.0.1", scope.Port.ToString());
            Wait(ui, () => !editor.Pending, () => "Read-only check timed out");
            Check(gen.Writes == before && editor.UseTarget.IsEnabled == both,
                "probe " + editor.ProbeStatus.Text + " " + editor.ScopeSummary.Text);
        }
        try
        {
            string file = Path.Combine(root,"signal.atevis");
            SignalExample.Create().Save(file,false);
            using (var app = new PcsWorkspace(Path.Combine(root,"studio")))
            {
                var desk = app.Desk;
                var ui = app.Ui;
                desk.AttachWindow(ui.Window);
                app.Open(file);
                app.Page("测试环境");
                var editor = desk.InstrumentsEditor!;
                using (var closed = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    closed.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                    editor.SignalLink = _ => gen.Profile();
                    editor.Connect("fixture", "127.0.0.1", ((IPEndPoint)closed.LocalEndPoint!).Port.ToString());
                    Wait(ui, () => !editor.Pending, () => "closed scope port");
                    Check(gen.Writes == 0 && !editor.UseTarget.IsEnabled && editor.ProbeDevices.IsEnabled &&
                        editor.ScopeSummary.Text.Contains("没有可执行") &&
                        WorkflowPage.Tree(editor).OfType<TextBlock>().Count(t => t.Text.Contains("连接被拒绝")) == 1,
                        "a refused scope connection should give one actionable message and allow retry");
                    ViewShot(ui, "signal-disconnected", capture);
                }
                Connect(ui, editor, false);
                editor.RunRange.SelectedIndex = 1;
                ui.WaitForIdle();
                var choices = WorkflowPage.Tree(editor).OfType<CheckBox>().Where(c => c.Name?.StartsWith("TestItem_") == true).ToArray();
                Check(choices.Length == 4 && choices.Count(c => c.IsEnabled) == 1, "expected only scope capture available");
                void Press(Control c)
                {
                    app.View("Board").BringIntoView(c);
                    app.Click(c);
                }
                Press(choices[0]);
                Check(editor.UseTarget.IsEnabled && editor.ScopeSummary.Text.Contains("1/4"),"partial " + editor.ScopeSummary.Text);
                ViewShot(ui, "signal-subset", capture);
                editor.RunRange.SelectedIndex = 0;
                Connect(ui, editor, true);
                Check(!desk.Shell.Find<Button>("Run").IsEnabled && !desk.Shell.Find<MenuItem>("StepMenu").IsEnabled,
                    "pending target permits execution");
                app.Page("测试流程");
                app.Page("测试环境");
                editor = desk.InstrumentsEditor!;
                Check(editor.UseTarget.IsEnabled && editor.ScopeHost.Text == "127.0.0.1" &&
                    editor.SignalPort.Text == "fixture" && gen.Writes == 0, "target draft lost");
                ViewShot(ui, "signal-environment", capture);
                Check(editor.UseTarget.WindowBounds.Bottom <= app.View("Board").WindowBounds.Bottom, "apply target below fold");
                Press(editor.UseTarget);
                Check(desk.InstrumentTarget is { Live:true } && desk.Page == "测试流程" &&
                    gen.Writes == 0, "application must not start " + desk.Status);
                ui.PressKey(Key.F11);
                Wait(ui, () => desk.Paused || desk.Pending.IsCompleted, () => desk.Status);
                Check(desk.Paused && gen.Writes == 0 && !desk.Shell.Find<MenuItem>("CloseProjectMenu").IsEnabled, "F11 " + desk.Status);
                ui.PressKey(Key.W, KeyModifiers.Ctrl);
                ui.WaitForIdle();
                Check(desk.Paused && desk.ClosePrompt == null && desk.Project.Name == "FY3900_Scope","close during debug");
                ViewShot(ui, "signal-debug", capture);
                app.Button("DebugProjectView");
                Check(desk.Page == "工程视图" && app.View("Board").Content is ViewDeck, "hosted view " + desk.Status);
                ui.PressKey(Key.F5);
                Wait(ui, () => desk.Pending.IsCompleted && desk.DebugPanel == null, () => desk.Status);
                Check(gen.Writes == 40 && !gen.Unsafe && gen.Fields.SequenceEqual(initial) && desk.Status.Contains("合格"),
                    $"Studio manual run {gen.Writes} {desk.Status}");
                app.Page("工程视图");
                ViewShot(ui, "signal-results", capture);
                ui.PressKey(Key.W, KeyModifiers.Ctrl);
                ui.WaitForIdle();
                Check(!ui.Window.IsClosed && desk.Project.Name == "Untitled" && desk.InstrumentTarget == null, "clear project and instruments");
                app.Open(file);
                Check(desk.Shell.Find<Button>("Run").Text == "仿真" && desk.InstrumentTarget == null, "reopen unarmed");
                Console.WriteLine("Studio read-only matching, partial range, F11, project view, F5, restoration and close passed.");
            }

            string package = RunPackage.Publish(root, SignalExample.Create());
            var profile = new StationProfile(["A"],StationMode.Batch,1,[]);
            using var instance = new RunnerInstance(Path.Combine(root,"runner"));
            RunnerHost host = null!;
            RunnerWindow view = null!;
            using var runner = TestSession.Start("Runner", () =>
            {
                var dispatcher = Application.Current!.Dispatcher;
                host = new(instance,action => dispatcher.TryPost(action),profile,"desktop");
                view = new(new RunnerModel(host.Bench));
                return view.Root;
            },1100,720,backend:BackendKind.Offscreen,initialize:app => app.Theme = RunnerTheme.Value);
            using var lifetime = host;
            using var bindings = new RunnerBindings(runner.Window,view,host);
            var model = view.ViewModel;
            model.Load(package);
            void Click(Control control)
            {
                runner.WaitForIdle();
                var r = control.WindowBounds;
                Check(control.IsEffectivelyEnabled && control.IsEffectivelyVisible && r.Width > 0 && r.Height > 0 &&
                    r.Right <= runner.Window.ClientSize.Width + 1 && r.Bottom <= runner.Window.ClientSize.Height + 1,
                    $"inaccessible control {control.Name} {r} {model.Status}");
                runner.ClickAt(r.X+r.Width/2, r.Y+r.Height/2);
                runner.WaitForIdle();
            }
            void Button(string name) => Click(view.Find<Button>(name+"Key"));
            Button("Environment");
            var env = bindings.InstrumentsEditor!;
            Connect(runner, env, true);
            ViewShot(runner, "signal-runner-settings", capture);
            var scroll = WorkflowPage.Tree(view.Find<Border>("StationSettings")).OfType<ScrollViewer>().First();
            scroll.BringIntoView(env.UseTarget);
            Click(env.UseTarget);
            Check(!host.Bench.Configuring && model.Target?.Live == true && !model.AnyRunning && gen.Writes == 40,
                "manual Runner target " + model.Status);
            Click(bindings.Input("A"));
            bindings.Input("A").InsertText("LOCAL-01");
            runner.PressKey(Key.Enter);
            runner.WaitForIdle();
            Check(!model.AnyRunning && gen.Writes == 40, "scanner must not start instruments");
            ViewShot(runner, "signal-runner", capture);
            Button("Start");
            Wait(runner, () => !model.AnyRunning, () => model.Status);
            Check(model.Finished && model.CanReport && model.Active!.DataFile?.Saved == true &&
                gen.Writes == 80 && gen.Fields.SequenceEqual(initial) && model["A"].State.StartsWith("合格"),
                $"Runner {gen.Writes} {model.Status} {model.Details}");
            Button("Page");
            Check(model.Viewing && model.CompletedOutputs != null, "shared view " + model.Status);
            ViewShot(runner, "signal-runner-results", capture);
            runner.Window.RequestResize(800,480);
            ViewShot(runner, "signal-runner-compact", capture);
            var archive = new RunArchive(instance.Storage);
            var row = archive.SearchAsync("").GetAwaiter().GetResult().Rows.Single();
            var record = archive.ReadAsync(row.Key).GetAwaiter().GetResult();
            Check(!record.Run.Simulation && record.Run.Purpose == TestRunPurpose.Diagnostic &&
                record.IntegrityVerified && record.Traces.Length == 8, "runner archive");
            runner.Window.RequestResize(1100,720);
            Button("Page");
            Button("Next");
            Button("Environment");
            var partial = bindings.InstrumentsEditor!;
            Connect(runner, partial, false);
            partial.RunRange.SelectedIndex = 1;
            runner.WaitForIdle();
            var first = WorkflowPage.Tree(partial).OfType<CheckBox>().Single(c=>c.Name == "TestItem_g0");
            if (!first.IsChecked) Click(first);
            Click(partial.UseTarget);
            Check(model.Target?.Selection.Coverage == "1/4", "runner one item");
            bindings.Input("A").Text = "LOCAL-02";
            runner.WaitForIdle();
            Button("Start");
            Wait(runner, () => !model.AnyRunning, () => model.Status);
            Check(model.Finished && model.Active!.DataFile?.Saved == true && model.Status.Contains("1/4") &&
                !model["A"].State.StartsWith("合格") && gen.Writes == 80, "partial runner " + model.Status);
            var review = model["A"].Result!;
            Check(review is { Status:"待复核", Coverage:"1/4", Rows.Length:10, Steps: > 0 and < 40 } &&
                ReviewLine.Reason(review).Contains("整套未判定") &&
                review.Rows.Any(x => x.Row.Reading == "10 kHz") && review.Rows.All(x => !x.Row.Reading.Contains("E-")),
                "partial results must show actual readings, executed steps and coverage");
            var partialRow = archive.SearchAsync("部分").GetAwaiter().GetResult().Rows.Single();
            var subset = archive.ReadAsync(partialRow.Key).GetAwaiter().GetResult();
            Check(subset.IntegrityVerified && subset.Traces.Length == 2 && !subset.Run.Simulation &&
                subset.Run.Verdict == TestVerdict.Indeterminate && partialRow.Coverage == "1/4", "scope-only archive");
            using (var data = new Ate.DataFiles.PortableData(model.Active!.DataFile!.File!))
            {
                data.Verify(default);
                Check(data.Stations.Single().Origin == "本机实测 · 部分 1/4","partial file");
            }
            ViewShot(runner,"signal-runner-partial",capture);
            model.Load(package);
            Check(model.Target == null, "new package cleared target");
            Console.WriteLine("Runner hosted configuration, manual test, shared views, durable archive and reset passed.");
        }
        finally { scope.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
