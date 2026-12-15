using System.Diagnostics;
using Ate;
using Ate.Scripts;
using Ate.Views;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

internal static class InstrumentChecks
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void Refuse(Action action, string message)
    {
        try { action(); }
        catch (Exception e) when (e.Message.Contains(message)) { return; }
        throw new InvalidOperationException("Expected " + message);
    }

    public static void Run(string root, string output, string[] args)
    {
        var editorPath = Path.Combine(root, "editor");
        using (var f = new StudioFixture(editorPath, output, args))
        {
            var model = f.Model;
            var session = f.Session;
            session.PressKey(Key.I, KeyModifiers.Alt | KeyModifiers.Ctrl);
            session.WaitForIdle();
            var manager = f.Page("InstrumentsView");
            void Operation(string name, SimpleSharp.Gui.Dsl.DslComponent page)
            {
                var timer = Stopwatch.StartNew();
                f.Click(name, page);
                f.Wait();
                Check(timer.Elapsed.TotalSeconds < 5, "instrument interaction time");
            }
            InstrumentPanel Panel(string role)
            {
                model.OpenManager();
                session.WaitForIdle();
                model.InstrumentId = model.Instruments.Single(row => row.Role == role).Id;
                f.Click("PanelKey", manager);
                var page = f.Dock.Panel(role);
                Check(page.Root.IsEffectivelyVisible, role + " hidden " + model.ScriptStatus);
                return page;
            }
            Check(model.Instruments.Length == 4 && model.Instruments.All(r => r.State == "未连接"), "offline");
            f.Click("SetupKey", manager);
            f.Click("RemoveKey", manager);
            Check(model.ConfiguringInstrument && !model.ScriptDirty && model.ScriptStatus.Contains("未绑定"), "used device deletion");
            f.Fill("RoleInput", "backup", manager);
            f.Fill("ResourceInput", "Backup-{station}", manager);
            f.Click("AddKey", manager);
            Check(model.Instruments.Last() is { Role: "backup", Resource: "Backup-A" }, model.ScriptStatus);
            f.Click("SetupKey", manager);
            f.Fill("ResourceInput", "Rack-Backup", manager);
            f.Click("UpdateKey", manager);
            Check(model.Instruments.Last().Resource == "Rack-Backup", "edit role");
            f.Click("SetupKey", manager);
            f.Click("RemoveKey", manager);
            Check(model.Instruments.Length == 4 && !model.ScriptDirty, "round-trip edits");
            Operation("ConnectKey", manager);
            Check(model.ManualConnected && !model.CanRunScript && !model.CanDebugScript, model.ScriptStatus);
            var load = Panel("load");
            f.Fill("ParameterInput", "2", load);
            Operation("ExecuteKey", load);
            Check(load.ViewModel.Reading == "2 A", model.ScriptStatus + load.ViewModel.Reading);
            var meter = Panel("meter");
            Operation("ExecuteKey", meter);
            Check(meter.ViewModel.Reading == "4.94 V", model.ScriptStatus + meter.ViewModel.Reading);
            var scope = Panel("scope");
            Operation("ExecuteKey", scope);
            Check(scope.ViewModel.HasSamples && scope.ViewModel.Description.Contains("128"), scope.ViewModel.Description);
            f.Capture("manual-scope");
            Check(f.Workspace.Float("@instrument-scope").Succeeded, "float panel");
            session.WaitForIdle();
            Check(f.Workspace.Snapshot.FloatingWindows.Length == 1 && scope.ViewModel.HasSamples, "retained scope");
            Check(f.Workspace.DockBack("@instrument-scope").Succeeded, "dock back");
            session.WaitForIdle();
            meter = Panel("meter");
            Operation("FaultKey", meter);
            Check(meter.ViewModel.State == "模拟断线" && !meter.ViewModel.CanRead && load.ViewModel.CanRead, "injected disconnect");
            model.OpenManager();
            session.WaitForIdle();
            f.Capture("instrument-manager");
            Operation("ResetKey", manager);
            Check(load.ViewModel.Reading == "—" && !scope.ViewModel.HasSamples && meter.ViewModel.CanRead, "clear stale samples");
            meter = Panel("meter");
            Operation("ExecuteKey", meter);
            Check(meter.ViewModel.Reading == "5 V", meter.ViewModel.Reading);
            model.OpenManager();
            session.WaitForIdle();
            Operation("CloseKey", manager);
            Check(model.CanRunScript && !model.ManualConnected && BenchReservation.InUse == 0, "unlock");
            Check(new RunArchive(editorPath).SearchAsync("").Result.Rows.Length == 0, "manual operation wrote history");
            f.Click("RunKey");
            f.Wait();
            Check(model.ScriptStatus.Contains("Pass"), model.ScriptOutput);
            Operation("ConnectKey", manager);
            model.OpenDocument(0);
            model.ScriptSource += "// edit";
            Check(!meter.ViewModel.CanRead && meter.ViewModel.State == "需重连", "snapshot mismatch");
        }
        Check(BenchReservation.InUse == 0, "studio shutdown");
        CheckLocks(root).GetAwaiter().GetResult();
        Console.WriteLine("Manual panels, shared state, signal, reset, stale snapshot, isolation and release verified.");
    }

    private static async Task CheckLocks(string root)
    {
        var project = Templates.Laboratory(Templates.Demo());
        var run = project with
        {
            Lab = (Templates.Demo() with { SdkVersion = "1.0" }).Text(),
            Flow = "async function flow(){await ate.device('meter').read('read',0,{low:4,high:6,delayMs:1300});}"
        };
        using (var manual = new ManualBench(project, "A", default))
        {
            Refuse(() => ScriptBench.RunAsync(root, run, "B", "BLOCK").GetAwaiter().GetResult(), "手动操作");
            Refuse(() => new ManualBench(project, "B", default), "手动操作");
            using var separate = new ManualBench(Templates.Laboratory(Templates.Demo("Solo")), "B", default);
            Check(separate.Read("meter", "read", 0, default).Value == 5, "independent meter");
            Refuse(() => manual.Read("load", "set", 55, default), "范围");
            using var child = Process.GetProcessById(manual.WorkerId);
            Refuse(() => manual.Read("load", "bad", 1, default), "Load routing error");
            Check(manual.Faulted && child.HasExited, "fault worker exit");
            manual.Reset(default);
            Check(manual.Read("meter", "read", 0, default).Value == 5, "manual restart");
            manual.InjectDisconnect("meter");
            Refuse(() => manual.Read("meter", "read", 0, default), "断线");
        }
        var test = Task.Run(() => ScriptBench.RunAsync(root, run, "A", "RUN"));
        var timer = Stopwatch.StartNew();
        while (VirtualLease.InUse == 0 && !test.IsCompleted && timer.Elapsed.TotalSeconds < 5) await Task.Delay(5);
        Check(VirtualLease.InUse > 0, "test operation pending");
        Refuse(() => new ManualBench(project, "B", default), "自动测试");
        Check((await test).Result.Verdict == TestVerdict.Pass, "test while hand blocked");
        for (int n = 0; n < 3; n++)
        {
            using var manual = new ManualBench(project with { Flow = "throw new Error('should not call flow')" }, "A", default);
            Check(manual.Read("meter", "read", 0, default).Value == 5, "fresh manual connection");
        }
        Check(BenchReservation.InUse == 0 && VirtualLease.InUse == 0, "resource leak");
    }
}
