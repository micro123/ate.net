using Ate;
using Ate.Controls;
using Ate.Views;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class StationChecks
{
    public static void RemoteStudioUI(string root, string output, string[] args)
    {
        if (args is ["--remote-peer", var address,var number,var station,..])
        {
            StudioDialog(root,output,args,address,int.Parse(number),station);
            return;
        }
        string storage = Path.Combine(root,"target");
        string exe = Environment.GetEnvironmentVariable("ATE_RUNNER_EXE") ?? Binary("Ate.Runner.Headless");
        int port = OpenPort();
        using var target = new RunnerClient(storage,exe);
        target.Request("status");
        Manage(exe,storage,"enable","127.0.0.1",port.ToString());
        Manage(exe,storage,"permissions","true","true");
        StudioDialog(root,output,args,"127.0.0.1",port,"D",target);
        Manage(exe,storage,"disable");
    }

    private static void StudioDialog(string root, string output, string[] args, string host, int port,
        string station, RunnerClient? local = null)
    {
        var project = VisualExamples.LoadSweep();
        var file = Path.Combine(root,"LoadSweep.atevis");
        project.Save(file);
        VisualDesk desk = null!;
        using var ui = TestSession.Start("Studio Remote", () =>
        {
            desk = new VisualDesk(root,Application.Current!.Dispatcher);
            return desk.Shell.Root;
        }, 1024,600,backend:BackendKind.Offscreen,initialize:app => app.Theme = ConsoleBindings.StudioTheme());
        try
        {
            desk.AttachWindow(ui.Window);
            desk.OpenInitialProject(file);
            string? chosen = null;
            desk.ChooseRemotePackage = () => chosen;
            Button Key(string name) => desk.Shell.Find<Button>(name);
            Panel Props() => (Panel)desk.Shell.Find<ScrollViewer>("Inspector").Content!;
            void Inspect(string action)
            {
                ui.WaitForIdle();
                var button = Props().Children.OfType<Button>().Single(b => b.Text.Contains(action));
                desk.Shell.Find<ScrollViewer>("Inspector").BringIntoView(button);
                Click(ui,button);
            }
            desk.Select("amps");
            Inspect("监视变量");
            desk.Select("meter");
            Inspect("监视变量");
            desk.Select("load");
            var rule = Props().Children.OfType<Grid>().Single();
            ((ComboBox)rule.Children[0]).SelectedIndex = 1;
            ((TextBox)rule.Children[1]).Text = "0.5";
            Inspect("设置断点");
            Click(ui,Key("RemoteKey"));
            var overlay = desk.Shell.Find<Border>("RemotePage");
            var panel = (RemoteWorkspace)overlay.Child!;
            void Wait(Func<bool> test, string part) => Until(ui,test,() => $"{part}   {desk.Status}   {panel.Notice.Text}    {panel.Session}");
            void Ready(string part) => Wait(() => !panel.Working,part);
            void Resize(int width,int height,string name)
            {
                ui.Window.RequestResize(width,height);
                ui.WaitForIdle();
                string[] commands = desk.Shell.Find<Grid>("DebugScreen").Visible ?
                    ["RemoteKey","Target","Pause","Step","StepOver","StepOut","Stop","DebugLocate","DebugView"] :
                    ["RemoteKey","Target","Run","Step","Stop"];
                foreach (string key in commands)
                {
                    var b = Key(key);
                    Check(b.IsEffectivelyVisible && b.WindowBounds.Width > 30 && b.WindowBounds.Right <= width,
                        "missing toolbar " + key + " " + b.WindowBounds);
                }
                Picture(ui,output,args,name);
            }
            Check(overlay.Visible && panel.ConnectKey.IsEnabled && !panel.Online,"connection panel");
            Check(!Key("New").IsEnabled && !Key("Save").IsEnabled && !Key("Run").IsEnabled && !Key("Step").IsEnabled,
                "no local actions over the target page");
            Resize(800,480,"remote-studio-connect");
            panel.HostInput.Text = host;
            panel.PortInput.Text = port.ToString();
            if (args.Contains("--discover"))
            {
                string source = Environment.GetEnvironmentVariable("ATE_MDNS_ADDRESS")!;
                panel.NetworkPick.SelectedIndex = panel.NetworkPick.Items!.Cast<string>().ToList().FindIndex(s => s.Contains(source));
                Click(ui,panel.SearchKey);
                int Found() => panel.FoundPick.Items?.Cast<string>().ToList().FindIndex(s => s.Contains(host+":"+port)) ?? -1;
                Wait(() => Found() >= 0,"announcement " + panel.SearchStatus.Text);
                panel.FoundPick.SelectedIndex = Found();
                Click(ui,panel.UseFound);
            }
            panel.AliasInput.Text = "负载实验台";
            Click(ui,panel.ConnectKey);
            Ready("handshake");
            Check(panel.Online && panel.Delivery.IsEffectivelyVisible,"connect " + desk.Status);
            Console.WriteLine("Studio connected to " + panel.Connection!.Welcome.OS + " " + panel.Connection.Welcome.Architecture +
                " " + panel.Connection.Welcome.Mode + (args.Contains("--discover") ? " via discovery" : " directly"));
            Click(ui,panel.ConnectTab);
            Click(ui,panel.SaveKey);
            Check(panel.SavedPick.SelectedIndex == 1,"save exact Runner");
            Click(ui,panel.ProgramTab);
            Click(ui,panel.BuildKey);
            Ready("build project");
            Check(panel.SendKey.IsEnabled && desk.LastPackage != null,"generated package " + desk.Status);
            Click(ui,panel.SendKey);
            Ready("stage");
            Check(panel.Plan?.DebugStations.Contains(station) == true && panel.View?.Effective == null,
                "candidate only " + desk.Status + " " + panel.Restriction.Text);
            panel.StationPick.SelectedIndex = Array.IndexOf(panel.Plan!.DebugStations,station);
            Check(panel.Station == station && panel.DebugKey.IsEnabled,"debug action " + desk.Status);
            Resize(800,480,"remote-studio-package");
            Resize(1024,600,"remote-studio");
            Click(ui,panel.DebugKey);
            void Pause(string node) => Wait(() => desk.Paused && !panel.Signalling && panel.Session?.Pause?.Node == node && desk.Selected == node,"pause " + node);
            Pause("load");
            Check(desk.Busy && !overlay.Visible && panel.Session!.Pause!.Input == 0.5 &&
                panel.Session.Pause.Watches["amps"] == 0.5 && !desk.Shell.Find<ScrollViewer>("Inspector").IsEnabled,
                "private current invocation " + desk.Status);
            var exact = panel.Session!.DebugId;
            var pause = panel.Session.Pause!.PauseId;
            Resize(1440,900,"remote-studio-debug");
            panel.Connection!.Dispose();
            Wait(() => panel.Stale && !Key("Run").IsEnabled,"offline");
            Check(!Key("Stop").IsEnabled && desk.Busy && desk.Shell.Find<TextBlock>("Header").Text.Contains("过期"),
                "no silent local fallback");
            Resize(800,480,"remote-studio-stale");
            Click(ui,Key("RemoteKey"));
            Click(ui,panel.ConnectKey);
            Wait(() => !panel.Working && panel.RecoverKey.Text == "接回调试","status before reattach");
            Click(ui,panel.RecoverKey);
            Pause("load");
            Check(panel.Session.DebugId == exact && panel.Session.Pause?.PauseId == pause && !overlay.Visible,
                "same invocation after reattach");
            Click(ui,Key("Step"));
            Pause("meter");
            Click(ui,Key("Step"));
            Pause("test");
            double expected = station == "D" ? 4.92 : 4.995;
            Check(Math.Abs(panel.Session!.Pause!.Input - expected) < 1e-8 &&
                Math.Abs(panel.Session.Pause.Watches["meter"] - expected) < 1e-8,"target voltage " + desk.Status);
            Click(ui,Key("RemoteKey"));
            Click(ui,panel.ObserveTab);
            Resize(1024,600,"remote-studio-live");
            Check(panel.LiveView.Selected != null && panel.StationStatus.Text.Contains("暂停") && panel.WatchPick.SelectedItem?.ToString() == "调试 " + station,
                "live monitor " + panel.StationStatus.Text + " " + panel.WatchPick.SelectedItem);
            panel.LiveView.Search.Text = "meter";
            ui.WaitForIdle();
            Check(panel.LiveView.Selected is { Count:2 }, "missing trend points after reconnect");
            panel.LiveView.Search.Text = "";
            Click(ui,panel.BackKey);
            Click(ui,Key("Pause"));
            Wait(() => !desk.Busy || panel.Session?.Pause is { Node:"load",Input:1 },"next stop or completed");
            if (desk.Busy) Click(ui,Key("Pause"));
            Wait(() => !desk.Busy,"terminal debug");
            Check(panel.Session is { Phase:"completed" } && panel.View?.Controller == null &&
                desk.Log.Lines.Any(l => l.Step?.Id == "meter" && l.Station == station),"debug log " + desk.Status);
            if (station == "D") Check(desk.Log.Lines.Any(l => l.Step?.Id == "verify" && l.Message.Contains("-1.6")),
                "deviation visible in the remote log");
            Click(ui,Key("RemoteKey"));
            Click(ui,panel.ResultsTab);
            Click(ui,panel.LastKey);
            Ready("verified result");
            Check(panel.ResultInfo.Text.Contains("已核验") && panel.ResultView.Selected != null, "result " + desk.Status);
            Resize(800,480,"remote-studio-result");
            if (local != null)
            {
                Click(ui,panel.HistoryKey);
                Ready("history");
                Check(panel.ReadKey.IsEnabled,"explicit archive access " + desk.Status);
                Click(ui,panel.ReadKey);
                Ready("archive detail");
                Check(panel.ResultInfo.Text.Contains("已核验"),"per-station result");
                string exe = Environment.GetEnvironmentVariable("ATE_RUNNER_EXE") ?? Binary("Ate.Runner.Headless");
                Manage(exe,Path.Combine(root,"target"),"permissions","true","false");
                Wait(() => !panel.HistoryKey.IsEnabled && panel.LastKey.IsEnabled && panel.ResultView.Selected == null,
                    "revocation clears results");
                Click(ui,panel.ConnectTab);
                Click(ui,panel.DisconnectKey);
                Click(ui,panel.ConnectKey);
                Ready("same saved target");
                Click(ui,panel.ResultsTab);
                Click(ui,panel.LastKey);
                Ready("own result after reconnect");
                Check(!panel.HistoryKey.IsEnabled && panel.ResultInfo.Text.Contains("已核验"),"re-read only the original result");
                Click(ui,panel.ProgramTab);
                Click(ui,panel.ActivateKey);
                Check(panel.Approval.Visible && !local.Request("status").Loaded,"not activated before confirmation");
                Click(ui,panel.ConfirmKey);
                Ready("activate");
                var original = panel.View?.Effective?.PackageId;
                Check(original != null && local.Request("status").Loaded,"activate " + desk.Status);
                chosen = Path.Combine(root,"invalid.atepkg");
                File.WriteAllText(chosen,"{}");
                Click(ui,panel.FileKey);
                Ready("reject bad file");
                Check(!panel.SendKey.IsEnabled,"cannot accidentally send previous package");
                chosen = RunPackage.Publish(root,project with { Name="OtherProject" });
                Click(ui,panel.FileKey);
                Ready("read existing file");
                Click(ui,panel.SendKey);
                Ready("download different project");
                Check(!panel.CanStart && panel.ActivateKey.IsEnabled && panel.View?.Effective?.PackageId == original,
                    "mismatched project cannot debug");
                Click(ui,panel.ActivateKey);
                Click(ui,panel.ConfirmKey);
                Ready("switch");
                Check(panel.RollbackKey.IsEnabled && panel.View?.Effective?.PackageId != original,"rollback available");
                Click(ui,panel.RollbackKey);
                Click(ui,panel.ConfirmKey);
                Ready("rollback");
                Check(panel.View?.Effective?.PackageId == original && panel.CanStart, "restore previous " + desk.Status);
            }
            Click(ui,panel.BackKey);
            if (local != null)
            {
                var name = desk.Shell.Find<TextBox>("ProjectName");
                string saved = name.Text;
                name.Text = "Modified";
                Check(!Key("Run").IsEnabled && !Key("Step").IsEnabled,"changed name must not debug another package");
                name.Text = saved;
                Check(Key("Run").IsEnabled && Key("Step").IsEnabled,"restored name");
                desk.Select("supply");
                var supply = Props().Children.OfType<Grid>().Single();
                ((ComboBox)supply.Children[0]).SelectedIndex = 1;
                ((TextBox)supply.Children[1]).Text = "5.01";
                Inspect("设置断点");
            }
            Click(ui,Key(local == null ? "Step" : "Run"));
            Pause("supply");
            if (local != null)
                Check(panel.Session?.Pause is { Location.Reason:"condition", Input:5.01 } &&
                    desk.Shell.Find<TextBlock>("DebugInput").Text == "设定值 5.01 V", "remote fixed voltage in Studio");
            Click(ui,Key("Stop"));
            Wait(() => !desk.Busy,"stop");
            Check(panel.Session?.Phase == "cancelled","stopped " + desk.Status);
            if (local != null)
            {
                string flow = Path.Combine(root,"NestedCalls.atevis");
                NestedCalls().Save(flow);
                desk.OpenInitialProject(flow);
                Click(ui,Key("RemoteKey"));
                Click(ui,panel.BuildKey);
                Ready("build nested calls");
                Click(ui,panel.SendKey);
                Ready("upload nested calls");
                Check(panel.CanStart && panel.Plan!.DebugRestriction == null,"remote nested call capability " + desk.Status);
                Click(ui,panel.BackKey);
                Click(ui,Key("Step"));
                Pause("inner");
                Check(!Key("StepOut").IsEnabled, "top-level remote step out disabled");
                Click(ui,Key("StepOver"));
                Pause("outer");
                Click(ui,Key("Step"));
                Pause("again");
                Click(ui,Key("Step"));
                Pause("read");
                Check(desk.Shell.Find<TextBlock>("DebugPath").Text == "复核流程 › 复核采样 › 采样", "remote caller path");
                var inspector = desk.DebugPanel!;
                var detail = inspector.RuleView;
                Panel Details() => (Panel)detail.Content!;
                void Action(string text)
                {
                    var button = Details().Children.OfType<Button>().Single(b => b.Text == text);
                    detail.BringIntoView(button);
                    Click(ui,button);
                }
                var watch = inspector.Variables.Children.OfType<Grid>().Single(row => ((TextBlock)row.Children[1]).Text == "read");
                Click(ui,watch.Children[0]);
                var tree = (TreeDataGrid<string>)desk.Shell.Find<ScrollViewer>("Board").Content!;
                tree.SelectedKey = "check";
                Click(ui,inspector.EditPoint);
                var condition = Details().Children.OfType<Grid>().Single();
                ((ComboBox)condition.Children[0]).SelectedIndex = 1;
                ((TextBox)condition.Children[1]).Text = "7";
                Action("设置断点");
                Click(ui,Key("StepOut"));
                Pause("check");
                Check(panel.Session?.Pause is { Location.Reason:"condition" } current && current.Watches["read"] == 7,
                    "live remote breakpoint interrupts step out");
                Click(ui,inspector.EditPoint);
                Action("移除断点");
                Click(ui,Key("StepOut"));
                Pause("record");
                Click(ui,Key("StepOut"));
                Pause("loop");
                Click(ui,Key("StepOver"));
                Pause("end");
                Click(ui,Key("Pause"));
                Wait(() => !desk.Busy,"remote flow completion");
                Check(panel.Session?.Phase == "completed" && !desk.Shell.Find<Grid>("DebugScreen").Visible, "remote flow terminal");
                Console.WriteLine("Remote Studio nested flow: into, over, out, change watch and conditional breakpoint passed");
            }
            Click(ui,Key("RemoteKey"));
            Click(ui,panel.LocalKey);
            Check(!panel.SelectedTarget && !panel.Online && Key("Run").Text == "仿真" && desk.Station == "A",
                "back to unchanged local bench");
            Console.WriteLine($"Studio {station}: {expected:F3} V, pause, reattach, step, monitor, result, stop, explicit return passed");
        }
        finally { desk.ShutdownTarget(); }
    }
}
