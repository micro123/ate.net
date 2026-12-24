using System.Globalization;
using Ate;
using Ate.Controls;
using Ate.Runner;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    internal static void Monitor(string root, string[] args)
    {
        var arrival = new MonitorView();
        var clock = MeasurementSeries.FromSamples("sampleRate", "采样率", "Sa/s", [1e6, 5e8], periodMs: 2e-6);
        arrival.Show([clock], reset:true);
        Check(arrival.Readout.Value.Text == "500 MSa/s" && arrival.Position.Text.EndsWith("2 ns") &&
            arrival.Stats.Text.Contains("1 MSa/s") && clock[1] == 5e8 && clock.PeriodMs == 2e-6,
            "SI monitor labels must not rescale source data");
        var setup = new MeasurementSeries("setup","设定","V",[5]);
        var rated = new MeasurementSeries("check","电压","V",[5],limits:new(4.95,5.05));
        arrival.Show([setup],live:true,reset:true);
        arrival.Show([setup,rated],live:true);
        Check(arrival.Selected == rated, "late arrival of first judged measurement");
        arrival.Channels.SelectedKey = "setup";
        arrival.Show([setup,rated]);
        Check(arrival.Selected == setup, "manual selection wins after run");
        var range = new LimitRange(-2, 3);
        Check(range.Compare(-2) == ReadingState.Pass && range.Compare(3) == ReadingState.Pass &&
            range.Compare(3.01) == ReadingState.High && range.Compare(-2.01) == ReadingState.Low &&
            range.Compare(double.NaN) == ReadingState.Missing && new LimitRange(0,0).Compare(0) == ReadingState.Pass &&
            !new LimitRange(2,1).Valid, "inclusive limits and invalid data");
        var spike = new double[2_000_000];
        spike[1500000] = -20;
        spike[1500001] = 1;
        var acquired = new MeasurementSeries("spike", "尖峰", "A", spike);
        var alerts = acquired.WithBand(new(-1, 0));
        var points = TrendPlot.Envelope(alerts, 0, spike.Length);
        Check(alerts.Failures == 2 && acquired.Failures == 0 && alerts.NextAlert(-1) == 1500000 &&
              alerts.NextAlert(1500000) == 1500001 && alerts.NextAlert(1500001) == 1500000 &&
              points.Contains(1500000) && points.Contains(1500001) && points.Length < 2000 &&
              points.Order().SequenceEqual(points) && acquired.Min == -20 && acquired.Max == 1, "retained spikes");
        var observed = new MeasurementSeries("v", "电压", "V", [5, 6, 5], limits: new(4, 5),
            verdicts: [TestVerdict.Pass, TestVerdict.Fail, TestVerdict.Indeterminate]);
        Check(observed.Failures == 1 && observed.Reviews == 1 && observed.State(2) == ReadingState.Review &&
            !observed.CanSetBand, "never override a decision");
        CheckRunnerMonitor(root, args);
        using var app = new PcsWorkspace(root);
        var desk = app.Desk;
        void Picture(string name)
        {
            if (args.Contains("--capture")) app.Capture("monitor-" + name);
        }
        MonitorView View() => (MonitorView)app.View("Board").Content!;
        void Run()
        {
            app.Button("Run");
            Check(desk.Pending.Wait(20000), "monitor execution timeout");
            app.Ui.WaitForIdle();
            Check(!desk.Busy, "monitor ended " + desk.Status);
        }
        void WaitRead()
        {
            Check(desk.MonitorPending.Wait(10000), "reading monitor data");
            app.Ui.WaitForIdle();
        }
        string path = Path.Combine(root, "Sweep.atevis");
        var sweep = VisualExamples.LoadSweep();
        var steps = sweep.Blocks[..5];
        var loads = Enumerable.Range(0, 64).Select(i =>
            (i is 14 or 15 or 34 or 35 or 36 ? 2.8 : .98 + .5 * Math.Sin(.35 * i) + .18 * Math.Cos(1.1 * i))
                .ToString("F3", CultureInfo.InvariantCulture));
        steps[1] = steps[1] with { Values = string.Join(",", loads) };
        var proj = sweep with { Name = "Sweep", Blocks = steps };
        proj.Save(path);
        app.Open(path);
        app.Page("数值监视");
        Check(View().Empty.Visible, "no simulated data before run");
        Run();
        var view = View();
        Picture("studio");
        Check(view.Selected is { Node: "test", Count: 64, Failures: 5 } && view.Cursor == 63 &&
            view.Readout.State.Text.Contains("合格") && view.AlertsTotal.Text == "超限 5 点", $"finished trend {view.Selected?.Title} {desk.Status}");
        app.Click(view.Alerts);
        Check(view.Channels.ItemCount == 1 && view.Selected!.Failures == 5, "filter recovers past failures");
        app.Click(view.Alert);
        Check(view.Cursor == 14 && view.Readout.State.Text.Contains("偏低"), "locate low");
        Picture("alert");
        app.Click(view.ZoomIn);
        Check(view.Plot.Last - view.Plot.First == 31 && view.Cursor == 14, "zoom around cursor");
        app.Click(view.Fit);
        app.Click(view.Plot);
        app.Ui.PressKey(Key.Home);
        app.Ui.PressKey(Key.Right);
        Check(view.Cursor == 1, "keyboard cursor " + view.Cursor);
        app.Click(view.PlayButton);
        var wait = System.Diagnostics.Stopwatch.StartNew();
        while (view.Cursor == 1 && wait.ElapsedMilliseconds < 2000) app.Ui.Pump(10);
        Check(view.Cursor > 1, "replay advances");
        app.Click(view.PlayButton);
        Check(view.PlayButton.Text == "播放", "replay paused");
        app.Click(view.Alerts);
        app.Click(view.Search);
        app.Ui.CommitText("电压");
        Check(view.Channels.ItemCount == 2, "filter by name");
        app.Ui.PressKey(Key.Escape);
        Check(view.Channels.ItemCount == 5 && view.Channels.SelectedIndex == 4 && view.Selected?.Node == "test",
            "clear search, keep the same test");
        app.Click(view.Search);
        app.Ui.CommitText("no-match");
        Check(view.Selected == null && view.Empty.IsEffectivelyVisible, "empty search");
        app.Ui.PressKey(Key.Escape);
        Check(view.Selected?.Node == "test" && view.Channels.SelectedIndex == 4, "selection after empty search");
        app.Click(view.Channels.GetRealizedItem(3)!);
        Check(view.Selected?.Node == "meter" && view.Readout.State.Text.Contains("未设限"), "select raw reading");
        app.Click(view.Channels.GetRealizedItem(4)!);
        Check(view.Selected?.Node == "test", "return to test reading");
        foreach (var (w,h) in new[] { (1024,600), (1280,720), (1920,1080), (1440,900) })
        {
            app.Ui.Window.RequestResize(w, h);
            app.Ui.WaitForIdle();
            Check(view.Plot.WindowBounds.Height >= 40 && view.Plot.WindowBounds.Width >= 220 &&
                view.PlayButton.WindowBounds.Bottom <= view.WindowBounds.Bottom + 1 &&
                view.Readout.Rule.WindowBounds.Right <= view.WindowBounds.Right + 1,
                $"monitor {w}x{h} {view.Plot.WindowBounds} {view.WindowBounds}");
            if (w != 1440) Picture($"studio-{w}");
            if (view.SwitchPane.Visible)
            {
                app.Click(view.SwitchPane);
                Check(view.Channels.IsEffectivelyVisible, "show compact list");
                app.Click(view.SwitchPane);
            }
        }
        string export = Path.Combine(root, "review.csv");
        desk.ChooseRecording = _ => export;
        void Inspector(string id)
        {
            var button = desk.MonitorInfo!.Find<Button>(id);
            app.View("Inspector").BringIntoView(button);
            app.Click(button);
        }
        Inspector("Export");
        desk.Pending.Wait(5000);
        app.Ui.WaitForIdle();
        string row = File.ReadLines(export).ElementAt(15);
        Check(File.ReadLines(export).Count() == 65 && row.Contains(",Low,") && row.Contains("SIM-A") &&
            row.Contains("item/test") && Guid.TryParse(row.Split(',')[9], out var runId) &&
            new RunArchive(root).SearchAsync("Sweep").Result.Rows.Any(r => r.Key.Run == runId),
            "complete export regardless of cursor");
        app.Button("Target");
        Check(View().Selected == null && desk.Station == "B", "clear prior station");
        app.Page("运行历史");
        app.Choose("Tools", "查询");
        desk.HistoryPending.Wait(10000);
        app.Ui.WaitForIdle();
        var result = app.Panel("Board").Children.OfType<Button>().First(b => b.Content is Grid);
        app.Click(result);
        desk.HistoryPending.Wait(10000);
        app.Ui.WaitForIdle();
        app.Choose("Inspector", "查看过程记录");
        var journal = desk.Journal!;
        Check(journal.Find<DataGrid<int>>("Entries").ItemCount >= 256, "history journal");
        Check(desk.Shell.Find<Button>("Target").Text.EndsWith("A") && !desk.Shell.Find<MenuItem>("RunMenu").IsEnabled,
            "journal shows the archived station and cannot launch tests");
        journal.Find<TextBox>("Search").Text = "超限";
        app.Ui.WaitForIdle();
        Check(journal.Find<DataGrid<int>>("Entries").ItemCount == 5, "search journal");
        Picture("journal");
        journal.Find<TextBox>("Search").Text = "no-matching-steps";
        app.Ui.WaitForIdle();
        Check(journal.Find<DataGrid<int>>("Entries").ItemCount == 0, "empty journal");
        journal.Find<TextBox>("Search").Text = "";
        journal.Find<ComboBox>("Mode").SelectedIndex = 1;
        app.Ui.WaitForIdle();
        Check(journal.Find<DataGrid<int>>("Entries").ItemCount > 0, "engine events");
        app.Click(journal.Find<Button>("Return"));
        Check(desk.Shell.Find<Button>("Target").Text.EndsWith("B") && desk.Shell.Find<MenuItem>("RunMenu").IsEnabled,
            "journal restores editor context");
        app.Choose("Inspector", "回放测量数据");
        WaitRead();
        Check(View().Selected is { Count: 64, Failures: 5 } && View().Selected!.Completed(0) != null &&
            desk.MonitorTools!.Find<TextBlock>("ArchiveProject").Text == "Sweep  v1" &&
            desk.Shell.Find<Button>("Target").Text.EndsWith("A") && desk.Station == "B" &&
            !desk.Shell.Find<Button>("Run").IsEnabled && !desk.Shell.Find<MenuItem>("StepMenu").IsEnabled,
            "archive readback " + desk.Status);
        app.Ui.PressKey(Key.F5);
        app.Ui.WaitForIdle();
        Check(!desk.Busy && View().Selected?.Completed(0) != null, "cannot run from archive");
        Picture("history");
        app.Click(View().Alert);
        int cursor = View().Cursor;
        Guid? invocation = View().Selected!.Invocation(cursor);
        Check(invocation != null && row.EndsWith(invocation.Value.ToString("N")), "CSV step identity");
        Inspector("TraceStep");
        var entry = desk.Journal!.Find<DataGrid<int>>("Entries");
        Check(entry.SelectedIndex > 0 && desk.Journal.ViewModel.Detail.Contains(invocation!.Value.ToString("N")) &&
            entry.GetRealizedItem(entry.SelectedIndex) != null, "jump to recorded invocation " + desk.Journal.ViewModel.Detail);
        app.Click(desk.Journal.Find<Button>("Return"));
        Check(View().Cursor == cursor && View().Selected!.Invocation(cursor) == invocation, "return to same cursor");
        app.Page("测试序列");
        Check(desk.Shell.Find<Button>("Target").Text.EndsWith("B"), "resume active station after replay");
        void PumpUntil(Func<bool> done)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!done() && clock.ElapsedMilliseconds < 5000) app.Ui.Pump(10);
            Check(done(), "live Studio monitor " + desk.Status);
        }
        app.Button("Step");
        PumpUntil(() => desk.Paused);
        app.Page("数值监视");
        app.Button("Step");
        PumpUntil(() => desk.Paused && View().Selected?.Node == "supply");
        var live = View();
        Check(live.Live && desk.MonitorInfo!.Find<TextBlock>("Name").Text == "电源设定", "paused monitor");
        app.Click(live.Freeze);
        app.Button("Step");
        PumpUntil(() => desk.Paused && desk.Selected == "load");
        Check(live.Channels.ItemCount == 1, "frozen while stepping");
        app.Click(live.Freeze);
        Check(live.Channels.ItemCount == 2 && desk.Paused, "refresh even when debugger is still paused");
        app.Page("测试序列");
        Check(desk.Paused && desk.Status.Contains("已暂停") &&
            ((TreeDataGrid<string>)app.View("Board").Content!).SelectedKey == "load", "return to paused step");
        app.Page("数值监视");
        live = View();
        Check(live.Live && live.Channels.ItemCount == 2 && desk.Paused, "resume monitoring same run");
        app.Button("Stop");
        PumpUntil(() => !desk.Busy);
        Check(!live.Live && live.Channels.ItemCount == 2 && desk.Status.Contains("停止"), "canceled run retains readings");
        string pcs = Path.Combine(root, "PCS-Control.atevis");
        PcsExamples.Control().Save(pcs);
        app.Open(pcs);
        app.Page("数值监视");
        WaitRead();
        var channel = View().Selected!;
        Check(channel.PeriodMs > 0 && channel.Count > 1 && channel.Limits == null, "recorded channel");
        var info = desk.MonitorInfo!;
        info.Find<TextBox>("Low").Text = "-1";
        info.Find<TextBox>("High").Text = "0";
        Inspector("Apply");
        WaitRead();
        Check(View().Selected is { ReviewBand: true } && desk.Project.Digest() == VisualProject.Read(pcs).Digest(),
            "local band, untouched project " + desk.Status);
        Picture("channels");
        Inspector("Clear");
        Check(!View().Selected!.ReviewBand, "reset range");
        View().Show([alerts], reset: true);
        app.Ui.WaitForIdle();
        var redraw = System.Diagnostics.Stopwatch.StartNew();
        app.Click(View().Alert);
        for (int i = 0; i < 12; i++) View().Plot.Zoom(true);
        app.Ui.WaitForIdle();
        Check(View().Cursor == 1500000 && View().Readout.State.Text.Contains("偏低") &&
            View().Plot.Top == 1 && View().Plot.Bottom == -20, "long chart zoom and focus");
        Console.WriteLine($"Two million samples, jump and 12 zooms in {redraw.Elapsed.TotalMilliseconds:F1} ms (offscreen)");
        Console.WriteLine("Monitor readouts, trends, review, history, filtering and channels passed");
    }

    private static void CheckRunnerMonitor(string root, string[] args)
    {
        var demo = VisualExamples.LoadSweep();
        var project = demo with { Blocks = [..demo.Blocks, new("wait", BlockKind.Wait, "稳定时间", "amps", Value: 400)] };
        string file = RunPackage.Publish(root, project);
        RunnerModel model = null!;
        RunnerWindow window = null!;
        using var ui = TestSession.Start("Runner", () =>
        {
            model = new(Application.Current!.Dispatcher, Path.Combine(root, "runners"));
            window = new(model);
            return window.Root;
        }, 1080, 680, backend: BackendKind.Offscreen, initialize: app => app.Theme = RunnerTheme.Value);
        using var bindings = new RunnerBindings(ui.Window, window);
        void Click(Control button)
        {
            ui.WaitForIdle();
            var box = button.WindowBounds;
            ui.ClickAt(box.X + box.Width / 2, box.Y + box.Height / 2);
            ui.WaitForIdle();
        }
        void Until(Func<bool> done)
        {
            var timeout = System.Diagnostics.Stopwatch.StartNew();
            while (!done() && timeout.ElapsedMilliseconds < 6000) ui.Pump(10);
            Check(done(), "Runner monitor timed out " + model.Status);
        }
        var open = window.Find<Button>("MonitorKey");
        var monitor = window.Find<MonitorView>("Monitor");
        model.Load(file);
        model["A"].Serial = "MON-A";
        model["B"].Serial = "MON-B";
        model["C"].Serial = "MON-C";
        model["D"].Serial = "MON-D";
        model.Start();
        Click(open);
        Until(() => monitor.Selected != null && monitor.Selected.Count > 0);
        CheckIcon(open, "home");
        Check(monitor.Live && monitor.Freeze.Visible && model.Running, "live Runner monitor " + model.Status);
        Click(monitor.Freeze);
        var frozen = monitor.Selected;
        Until(() => !model.Running);
        Check(monitor.Frozen && monitor.Selected == frozen && model.Finished && model["D"].State.StartsWith("超限"), "freeze without pausing");
        Click(monitor.Freeze);
        Check(!monitor.Frozen && !monitor.Live && monitor.Selected is { Count: 3, Failures: 0 }, $"thaw after run {monitor.Frozen} {monitor.Live} {monitor.Selected?.Key} {monitor.Selected?.Count} {monitor.Selected?.Failures} {model.Status}");
        window.Find<ComboBox>("MonitorStation").SelectedIndex = 3;
        ui.WaitForIdle();
        Check(monitor.Selected is { Count: 2, Failures: 1 } && monitor.Readout.State.Text.Contains("偏低") &&
            window.Find<TextBlock>("MonitorTitle").Text.Contains("MON-D"), "separate stations");
        foreach (int width in new[] { 1080, 800 })
        {
            if (width == 800) ui.Window.RequestResize(800, 480);
            ui.WaitForIdle();
            Check(monitor.Plot.WindowBounds.Height > 35 && monitor.ZoomOut.WindowBounds.Bottom <= monitor.WindowBounds.Bottom,
                "compact monitor " + monitor.Plot.WindowBounds);
            if (!args.Contains("--capture")) continue;
            using var output = File.Create($"build/validation/monitor-runner-{width}.png");
            PngImage.Write(output, (int)ui.Window.PixelSize.Width, (int)ui.Window.PixelSize.Height, ui.Screenshot());
        }
        Click(window.Find<Button>("NextKey"));
        Check(!model.Monitoring && !open.IsEnabled && monitor.Selected == null && model["A"].Serial == "", "reset batch");
        CheckIcon(open, "monitor");
        model.Load(RunPackage.Publish(root, PcsExamples.Control()));
        model["A"].Serial = "PCS-A";
        while (model.NeedsCheck) model.ConfirmStep();
        model.Start();
        Until(() => model.Finished && !model.Running);
        Click(open);
        Check(monitor.Selected != null, "PCS numeric results " + model.Status);
        var choice = window.Find<ComboBox>("MonitorSource");
        choice.SelectedIndex = 1;
        choice.SelectedIndex = 2;
        Until(() => monitor.Selected?.PeriodMs > 0);
        Check(monitor.Selected!.Key.StartsWith(model.Package!.Visual!.Pcs!.Cases[1].Id + "/"), "last selected condition wins");
        Click(open);
        Check(window.Find<Grid>("Body").IsEffectivelyVisible, "return to operator");
    }
}
