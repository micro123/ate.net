using System.Diagnostics;
using Ate;
using Ate.Controls;
using Ate.Outputs;
using Ate.Runner;
using Ate.Scripts;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class StationChecks
{
    private static void Click(TestSession ui, Control control)
    {
        ui.WaitForIdle();
        var r = control.WindowBounds;
        Check(control.IsEffectivelyEnabled && control.IsEffectivelyVisible && r.Width > 0 && r.Height > 0 &&
            r.X >= 0 && r.Y >= 0 && r.Right <= ui.Window.ClientSize.Width + 1 && r.Bottom <= ui.Window.ClientSize.Height + 1,
            "invalid target " + control.Name + " " + r);
        ui.ClickAt(r.X + r.Width / 2, r.Y + r.Height / 2);
        ui.WaitForIdle();
    }

    private static void Until(TestSession ui, Func<bool> done, Func<string> detail)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.Elapsed < TimeSpan.FromSeconds(14)) ui.Pump(10);
        ui.WaitForIdle();
        Check(done(), detail());
    }

    private static void Desktop(string root, string output, string[] args)
    {
        var p = Project() with { Operator = OperatorPlan.Default with { Review = true, Checks = ["确认接线"] } };
        p = p.WithDisplay(ViewExamples.Stations(p, "voltage")) with
        {
            Dashboard = [new Tile("序列号 当前工位", 0, 0, 6, 1, "本站"), new Tile("状态 S01", 6, 0, 6, 1, "首站")]
        };
        string project = Path.Combine(root, "test.atevis");
        string package = RunPackage.Publish(root,p);
        string profile = Path.Combine(root, "line.atestations");
        p.Save(project);
        void Capture(TestSession ui, string name)
        {
            if (!args.Contains("--capture")) return;
            ui.WaitForIdle();
            var pixels = ui.Window.PixelSize;
            using var target = File.Create(Path.Combine(output, name + ".png"));
            PngImage.Write(target, (int)pixels.Width, (int)pixels.Height, ui.Screenshot());
        }

        VisualDesk desk = null!;
        string studio = Path.Combine(root,"station-studio");
        using (var ui = TestSession.Start("Station Studio", () =>
        {
            desk = new(studio, Application.Current!.Dispatcher);
            return desk.Shell.Root;
        }, 1080, 680, backend: BackendKind.Offscreen, initialize: app => app.Theme = ConsoleBindings.StudioTheme()))
        {
            desk.ChooseStations = _ => profile;
            desk.OpenInitialProject(project);
            desk.Page = "操作台";
            desk.Refresh();
            var tools = (Panel)desk.Shell.Find<ScrollViewer>("Tools").Content!;
            Click(ui,tools.Children.OfType<Button>().Single(b => b.Text == "工位与仪器"));
            var host = desk.Shell.Find<Border>("StationSettings");
            var settings = (StationEditor)host.Child!;
            settings.Mode.SelectedIndex = 1;
            settings.CountInput.Text = "8";
            Click(ui, settings.Generate);
            settings.ParallelInput.Text = "2";
            settings.Device.Text = "DAQ";
            settings.Capacity.Text = "8";
            settings.Access.SelectedIndex = 1;
            Click(ui,settings.Sequential);
            var rows = (Grid)settings.Rows.Content!;
            Check(rows.Children.Count == 8 && !settings.Same.IsEnabled, "channel assignment");
            var second = (Grid)rows.Children[1];
            var input = (TextBox)second.Children[4];
            input.Text = "1";
            Click(ui,settings.ApplyKey);
            Check(host.Visible && settings.Feedback.Text.Contains("CH1") && desk.Stations == null, "duplicate input " + settings.Feedback.Text);
            input.Text = "2";
            settings.Role.SelectedIndex = 1;
            settings.Device.Text = "Scope";
            settings.Access.SelectedIndex = 0;
            settings.Capacity.Text = "1";
            Click(ui,settings.Same);
            settings.Role.SelectedIndex = 0;
            Click(ui,settings.Export);
            Check(File.Exists(profile), settings.Feedback.Text);
            var saved = StationProfile.Read(profile);
            Check(saved.Stations.Length == 8 && saved.MaxParallel == 2 && saved.Mappings.Length == 2 &&
                saved.Mappings.Single(m => m.Role == "meter").Ports["S08"] == 8 &&
                saved.Mappings.Single(m => m.Role == "#wave").Ports.All(p => p.Value == 1), "two device policies");
            Capture(ui, "stations-editor");
            Click(ui, settings.ApplyKey);
            Check(!host.Visible && desk.Station == "S01" && desk.Project.Digest() == p.Digest(), desk.Status);
            Click(ui, desk.Shell.Find<Button>("Target"));
            Check(desk.Station == "S02" && desk.Shell.Find<ComboBox>("LogStation").Items!.Cast<string>().Contains("工位 S08"),
                "debug target and source filter");
            var board = (Panel)desk.Shell.Find<ScrollViewer>("Board").Content!;
            var slots = board.Children.OfType<Grid>().Single();
            Click(ui, slots.Children[0]);
            Check(desk.Station == "S01" && desk.Shell.Find<Button>("Target").Text.Contains("S01") &&
                desk.Project.Digest() == p.Digest(), "select a simulation target without editing the project");
            Click(ui, slots.Children[1]);
            Click(ui,desk.Shell.Find<Button>("Run"));
            Until(ui, () => !desk.Busy, () => desk.Status);
            Check(desk.Log.Lines.Any(line => line.Station == "S02") && desk.Status.Contains("合格"), desk.Status);
            var log = Directory.GetFiles(studio, "stations.json", SearchOption.AllDirectories).Single();
            Check(StationProfile.Read(log).Mappings.Length == 2, "Studio recorded effective settings");
            Click(ui, slots.Children[0]);
            var from = slots.Children[0].WindowBounds;
            var to = slots.Children[1].WindowBounds;
            ui.Drag(from.X + 32, from.Y + 20, to.X + 32, to.Y + 20, steps: 10);
            ui.WaitForIdle();
            Check(desk.Stations!.Stations.Take(2).SequenceEqual(["S02","S01"]) && desk.Station == "S01" &&
                desk.Stations.Mappings.Single(m => m.Role == "meter").Ports["S01"] == 1 &&
                desk.Project.Digest() == p.Digest(), "drag preserves target, named wiring and project");
            desk.Page = "数值监视";
            desk.Refresh();
            Check(!desk.MonitorTools!.Find<Panel>("Identity").Visible, "previous station readings cleared");
            Click(ui,desk.Shell.Find<Button>("New"));
            Check(desk.Stations == null && desk.Station == "A", "do not reuse wiring on another project");
        }

        RunnerModel model = null!;
        RunnerWindow view = null!;
        using var runner = TestSession.Start("Station Runner", () =>
        {
            model = new(Application.Current!.Dispatcher, Path.Combine(root, "station-runner"));
            view = new(model);
            return view.Root;
        }, 800, 480, backend: BackendKind.Offscreen, initialize: app => app.Theme = RunnerTheme.Value);
        using var bindings = new RunnerBindings(runner.Window, view);
        model.Load(package);
        model.ChooseStations = _ => profile;
        void Button(string name) => Click(runner, view.Find<Button>(name + "Key"));
        var overlay = view.Find<Border>("StationSettings");
        Button("Settings");
        var form = (StationEditor)overlay.Child!;
        Click(runner,form.Import);
        Check(form.Mode.SelectedIndex == 1 && form.CountInput.Text == "8" && form.Capacity.Text == "8", "profile import");
        Capture(runner, "stations-compact-editor");
        Click(runner,form.ApplyKey);
        Check(!overlay.Visible && model.Independent && bindings.Cards.Keys.SequenceEqual(model.ScanOrder) &&
            bindings.Input("S01").WindowBounds.Height >= 44, model.Status);
        void Scan(string id, string serial)
        {
            var input = bindings.Input(id);
            Click(runner,input);
            input.InsertText(serial);
            runner.PressKey(Key.Enter);
            runner.WaitForIdle();
            Check(model.Selected == id && !model.Running && model.NeedsCheck && model[id].Serial == serial,
                "scanner selects only " + id + " " + model.Status);
        }

        using (VirtualLease.EnterAsync("DAQ\u001fCH1",default).GetAwaiter().GetResult())
        {
            Scan("S01","SN-A");
            Button("Confirm");
            Button("Start");
            Until(runner,() => model["S01"].State == "等待仪器", () => model.Status);
            Check(!bindings.Input("S01").IsEnabled && bindings.Input("S02").IsEnabled &&
                !view.Find<Button>("SettingsKey").IsEnabled && !model.CanChange, "per-station interlock");
            Reject(() => model.Configure(null));
            Scan("S02","SN-B");
            Button("Confirm");
            Button("Start");
            Until(runner,() => !model.Running, () => model.Status);
            Check(model.AnyRunning && model.Finished && model.ReceiptPending && model.Readings.Keys.SequenceEqual(["S02"]) &&
                model.CompletedOutputs?.Snapshots.All(s => s.Identity.Station == "S02") == true, "separate outputs " + model.Status);
            var cards = (Grid)view.Find<Border>("Dashboard").Child!;
            string Field(int i) => ((TextBlock)((Border)cards.Children[i]).Child!).Text;
            Check(Field(0).Contains("SN-B") && Field(1).Contains("等待仪器"), "current and named status cards");
            Capture(runner, "stations-compact");
            Button("Monitor");
            Check(view.Find<TextBlock>("MonitorTitle").Text.Contains("S02") &&
                view.Find<TextBlock>("MonitorTitle").Text.Contains("SN-B"), "independent monitor");
            Button("Monitor");
            Button("Page");
            var deck = view.Find<ViewDeck>("Deck");
            Until(runner, () => deck.Canvas?.Source("stationA_v1") != null && !deck.Canvas.Loading, () => deck.Conclusion);
            Check(deck.CurrentStation == "S02" && deck.Canvas!.Page.Views.Length == 4 &&
                deck.Canvas.Source("stationA_v1")!.Identity.Station == "S02", "independent pages");
            Button("Page");
            Button("Receipt");
            Button("Next");
            Scan("S02","SN-C");
            Button("Confirm");
            Check(!model.NeedsCheck && model["S01"].Job.Running && model["S01"].Serial == "SN-A", "replace one only");
            runner.Window.RequestResize(1080,680);
            runner.WaitForIdle();
            Check(bindings.Input("S08").WindowBounds.Bottom <= view.Find<ScrollViewer>("StationScroll").WindowBounds.Bottom + 1,
                "eight rows fit the standard screen");
            Capture(runner, "stations-independent");
            Click(runner,bindings.Cards["S01"].Pick);
            Check(Field(0).Contains("SN-A"), "card follows selection");
            Button("Stop");
            Until(runner, () => !model.AnyRunning, () => model.Status);
            Check(model.Finished && model.ReceiptPending && model["S01"].State.StartsWith("已取消") &&
                model["S02"].Job.Confirmed == 1 && model["S02"].Serial == "SN-C", "only active cancelled " + model.Status);
            Check(bindings.VisibleLines.Count > 0 && bindings.VisibleLines[0] is
                { Station: "S01", Status: "已取消", IsDiagnostic: true } &&
                bindings.VisibleLines.All(r => r.Station == "S01"), "independent cancellation belongs to S01 only");
            Button("Receipt");
            Button("Next");
        }
        Click(runner,bindings.Cards["S02"].Pick);
        Button("Start");
        Until(runner, () => !model.AnyRunning, () => model.Status);
        Check(model["S02"].State.StartsWith("合格") && model.LastDirectory != null, "next product " + model.Status);
        Button("Receipt");
        Button("Next");
        runner.Window.RequestResize(800,480);
        runner.WaitForIdle();
        Button("Settings");
        form = (StationEditor)overlay.Child!;
        form.Mode.SelectedIndex = 0;
        Click(runner,form.ApplyKey);
        Check(!model.Independent && model.Ids.Length == 8, "same wiring batch mode");
        var scroller = view.Find<ScrollViewer>("StationScroll");
        Click(runner, bindings.Input("S01"));
        foreach (var id in model.ScanOrder)
        {
            var box = bindings.Input(id);
            Check(runner.Window.Context.FocusedControl == box && box.WindowBounds.Bottom <= scroller.WindowBounds.Bottom + 1,
                "scanner focus " + id + " " + box.WindowBounds + " in " + scroller.WindowBounds);
            box.InsertText("SN-" + id);
            runner.PressKey(Key.Enter);
            runner.WaitForIdle();
        }
        Check(!model.AnyRunning && scroller.VerticalOffset > 0 && model["S08"].Serial == "SN-S08", "batch scroll");
        Button("Confirm");
        Button("Start");
        Until(runner, () => !model.AnyRunning, () => model.Status);
        Check(model.ReceiptPending && model.Readings.Count == 8 && model.Ids.All(id => model[id].State.StartsWith("合格")),
            "actual batch " + model.Status);
        Button("Page");
        var overview = view.Find<ViewDeck>("Deck");
        overview.Stations.SelectedIndex = 7;
        Until(runner, () => overview.Canvas?.Source("stationB_v1")?.Identity.Station == "S08" && !overview.Canvas.Loading,
            () => overview.Conclusion);
        Check(overview.Canvas!.Source("stationA_v1")?.Identity.Station == "S07" &&
            overview.Canvas.View("stationB_v1").WindowBounds.Bottom <= overview.Area.WindowBounds.Bottom &&
            overview.Conclusion.Contains("SN-S08"), "compact group of template panels " + overview.Conclusion);
        Capture(runner, "stations-overview");
        runner.Window.RequestResize(1080,680);
        Until(runner, () => overview.Canvas?.Source("stationD_v1")?.Identity.Station == "S08" && !overview.Canvas.Loading,
            () => overview.Conclusion);
        Check(overview.Canvas!.Source("stationA_v1")?.Identity.Station == "S05", "second group of four");
        Button("Page");
        Button("Receipt");
        Button("Next");
        Button("Settings");
        Click(runner, ((StationEditor)overlay.Child!).DefaultKey);
        Check(bindings.Cards.Count == 4 && model.Profile == null && bindings.Input("D").IsEnabled, "restore legacy");
        // A boundary check on the form and layout, without launching 256 tests.
        Button("Settings");
        form = (StationEditor)overlay.Child!;
        form.CountInput.Text = StationProfile.Maximum.ToString();
        Click(runner, form.Generate);
        Check(((Grid)form.Rows.Content!).Children.Count == StationProfile.Maximum, "large form " + form.Feedback.Text);
        form.Role.SelectedIndex = 1;
        runner.WaitForIdle();
        Click(runner, form.ApplyKey);
        Check(model.Ids.Length == StationProfile.Maximum && bindings.Cards.Count == StationProfile.Maximum, "large layout " + form.Feedback.Text);
        scroller.BringIntoView(bindings.Input("S256"));
        runner.WaitForIdle();
        Check(bindings.Input("S256").WindowBounds.Bottom <= scroller.WindowBounds.Bottom + 1, "last visible station");
        model.Configure(new StationProfile(["Station_42"], StationMode.Batch, 1, []));
        runner.WaitForIdle();
        Check(!model.Single && bindings.Cards.ContainsKey("Station_42") && !view.Find<TextBlock>("PcsProfile").Visible,
            "ordinary single-station deployment");
        model.Configure(Profile() with { Mode = StationMode.Independent, MaxParallel = 1 });
        using (VirtualLease.EnterAsync("DAQ\u001fCH2",default).GetAwaiter().GetResult())
        {
            Scan("S02", "SN-LOCK");
            Button("Confirm");
            Button("Start");
            Until(runner, () => model["S02"].State == "等待仪器", () => model.Status);
            Scan("S01", "SN-QUEUE");
            Button("Confirm");
            Button("Start");
            Check(model["S01"].State == "排队中", "station awaits admission");
            Button("Stop");
            Until(runner, () => !model.Running, () => model.Status);
            Check(!model.Finished && model.NeedsCheck && !model.ReceiptPending && model.LastDirectory == null &&
                model["S02"].Job.Running && !model.CanChange, "queue cancellation has no receipt " + model.Status);
        }
        Until(runner, () => !model.AnyRunning, () => model.Status);
        Check(!model.CanChange && model["S02"].Job.ReceiptPending && model["S01"].Serial == "SN-QUEUE",
            "an inactive station still owns its receipt");
        Click(runner, bindings.Cards["S02"].Pick);
        Button("Receipt");
        Check(model.CanChange, "global interlock lifted after last review");
        Console.WriteLine("Studio to Runner, shared wiring form, independent monitor, cancellation, replacement and scrolling at 800/1080 passed");
    }
}
