using System.Diagnostics;
using Ate;
using Ate.Runner;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;
using static VirtualProduct;

internal static class ProductDesktop
{
    // Cover the view and native rendering separately from the installed-process tests.
    internal static void Operator(ProductRun ui, string output, string[] args)
    {
        RunnerModel model = null!;
        RunnerWindow view = null!;
        bool real = args.Contains("--win32");
        bool fullHd = !real && args.Contains("--1080p");
        using var session = TestSession.Start("Runner", () =>
        {
            model = new(Application.Current!.Dispatcher, ui.Storage);
            view = new(model);
            return view.Root;
        }, fullHd ? 1920 : 1280, fullHd ? 1080 : 720, backend:real ? BackendKind.Win32 : BackendKind.Offscreen,
            initialize:app => app.Theme = RunnerTheme.Value);
        var window = session.Window;
        if (real)
        {
            Ensure(window.TryGetScreenGeometry(out var screen) &&
                window.TrySetScreenBounds(new(screen.WorkArea.X + 40, screen.WorkArea.Y + 64, 1920, 1080)), "Runner screen");
            session.WaitForIdle();
        }
        if (real || fullHd) Ensure(window.PixelSize is { Width:1920, Height:1080 }, "Runner 1080p frame");
        Console.WriteLine($"Runner {(real ? "Win32" : "offscreen")} frame {window.PixelSize} at {window.Scale}x");
        using var bindings = new RunnerBindings(window, view);
        int finger = 0;
        void Tap(string key)
        {
            var button = view.Find<Button>(key);
            var b = button.WindowBounds;
            Ensure(b.Height >= 44 && b.Width >= 44 && button.IsEffectivelyEnabled && button.IsEffectivelyVisible &&
                b.X >= 0 && b.Y >= 0 && b.Right <= window.ClientSize.Width + 1 && b.Bottom <= window.ClientSize.Height + 1, key);
            Point point = new(b.X + b.Width/2, b.Y + b.Height/2);
            session.Touch(++finger, TouchPhase.Down, point);
            session.Touch(finger, TouchPhase.Up, point);
            session.WaitForIdle();
        }

        foreach (var p in All)
        {
            var plan = ui.Get(p,1);
            model.SelectPackage = () => plan.Path;
            session.WaitForIdle();
            Tap("BrowseKey");
            Ensure(model.Loaded && !model.Running && model.NeedsCheck && model.Package?.Release == plan.Release &&
                model.Package.PackageId == plan.Package.PackageId, "GUI load");
            string overview = model.Details;
            Ensure(!string.IsNullOrWhiteSpace(overview) && !overview.Contains(p.Fault), "fresh package overview");
            string[] ids = ProductRun.Serials(p, "GUI", "mixed");
            string order = plan.Package.Operation.Order;
            Ensure(window.Context.TryFocus(bindings.Input(order[0].ToString())), "scanner entry");
            foreach (char station in order)
            {
                var box = bindings.Input(station.ToString());
                Ensure(ReferenceEquals(window.Context.FocusedControl, box) && box.WindowBounds.Height >= 44, "scan " + station);
                box.InsertText(ids[station - 'A']);
                session.PressKey(Key.Enter);
                session.WaitForIdle();
            }
            Ensure(!model.Running && model.Confirmed == 0, "scan to start");
            Tap("ConfirmKey");
            Tap("ConfirmKey");
            Ensure(!model.Running && !model.NeedsCheck, "confirm to start");
            Tap("StartKey");
            var timer = Stopwatch.StartNew();
            while (model.Running && timer.Elapsed.TotalSeconds < 45) session.Pump(5);
            session.WaitForIdle();
            Ensure(!model.Running && model.Finished && model.CanReport && model.ReceiptPending &&
                model.LastDirectory != null && model.Details.Contains(p.Fault), p.Name + " " + model.Status + model.Details);
            string[] states = [model["A"].State, model["B"].State, model["C"].State, model["D"].State];
            string folder = model.LastDirectory!;
            ui.CheckBatch(plan, folder, ids, states);
            var rows = bindings.VisibleLines;
            Ensure(rows.Count == 3 * p.Measures + p.CompletedBeforeError + 1 &&
                rows[0] is { IsDiagnostic: true, Station: "C", Status: "异常", Reading: "", Rule: "" } &&
                rows[0].Item == p.Fault && rows[0].Serial == ids[2] &&
                bindings.Cards["C"].Note.Text == p.Fault && model.Details.Contains("driver.js:") &&
                rows[1] is { IsDiagnostic: false, Station: "B", Status: "超限" } &&
                rows.Count(r => r.Station == "C" && !r.IsDiagnostic) == p.CompletedBeforeError &&
                rows.All(r => r.Serial == ids[r.Station[0] - 'A']) &&
                view.Find<TextBlock>("Explanation").Text.Contains(p.Fault),
                $"{p.Name} review: {rows.Count} rows, first: {rows.FirstOrDefault()}");
            if (args.Contains("--capture"))
            {
                var size = window.PixelSize;
                using var file = File.Create(Path.Combine(output, $"line-{p.Name}.png"));
                PngImage.Write(file, (int)size.Width, (int)size.Height, session.Screenshot());
            }
            Tap("IssueKey");
            Ensure(bindings.VisibleLines.SequenceEqual(rows.Where(row => row.Attention)) &&
                bindings.VisibleLines.All(row => row.Station is "B" or "C"), p.Name + " station issue filter");
            Tap("ReceiptKey");
            Ensure(bindings.VisibleLines.SequenceEqual(rows.Where(row => row.Attention)), p.Name + " receipt moved selection");
            ProductRun.CheckReceipt(folder, plan);
            Tap("NextKey");
            Ensure(!model.Finished && !model.Running && !model.CanReport && !model.ReceiptPending &&
                model.NeedsCheck && model.Confirmed == 0 && model.LastDirectory == null && model.Details == overview &&
                model.Readings.Count == 0 && model.CompletedOutputs == null && model.OutputError == "" &&
                bindings.VisibleLines.Count == 0 && !view.Find<DataGrid<int>>("ReviewGrid").IsEffectivelyVisible &&
                model.Active is { DataFile: null, BatchId: null, JobId: null } &&
                model.Ids.All(id => model[id] is { Serial: "", State: "等待", RunId: null, Verdict: null, Result: null, Summary: "", Waiting: false }),
                p.Name + " did not return to its pre-scan overview and four empty stations");
        }
        ui.Reopen();
        Console.WriteLine("Runner view: all four layouts, ordered scans, confirmations, per-station outcomes and receipts verified.");
    }

    internal static void Review(ProductRun data, string root, string output, string[] args)
    {
        using var ui = new StudioFixture(root, output, args, width:1920, height:1080);
        var model = ui.Model;
        model.RunnerStorage = data.Storage;
        ui.Session.PressKey(Key.R, KeyModifiers.Ctrl | KeyModifiers.Alt);
        void Wait() => ui.Wait(() => model.ReviewBusy);
        Wait();
        var page = ui.Page("ReviewView");
        void Click(string key) { ui.Click(key,page); Wait(); }
        Click("SourceKey");
        Ensure(model.ReviewRows.Length == data.Records.Count, model.ReviewSummary);
        foreach (var p in All)
        {
            void Read(string serial)
            {
                ui.Fill("FilterInput", serial, page);
                Click("QueryKey");
                Click("ReadKey");
                Ensure(model.ReviewRows.Length == 1 && model.ReviewIdentity.Contains(serial) &&
                    data.Records[serial] == model.ReviewRows[0].Summary.Key && model.ReviewSummary.Contains("已核验"),
                    model.ReviewIdentity + model.ReviewSummary);
            }
            Read(p.Prefix + "REF-OUT-B");
            Ensure(model.ReportPreview is { } report && report.Pages.Sum(r => r.Length) == p.Measures &&
                report.Pages.SelectMany(r => r).Any(r => r.Verdict == "超限"), "designer lost verdict " + p.Name);
            Read(p.Prefix + "REF-ERR-C");
            Ensure(model.ReportPreview == null && model.ReviewDetails.Contains(p.Fault) &&
                model.ReviewRows[0].Summary.State == TestRunState.Error, "error details");
            Read(p.Prefix + "CAN-WAIT-A");
            Ensure(model.ReportPreview == null && model.ReviewRows[0].Summary.State == TestRunState.Cancelled, "cancel details");
            Read(p.Prefix + "RST-OK-A");
            Ensure(model.ReviewIdentity.Contains("v3") && model.ReviewIdentity.Contains("Pass") &&
                model.ReportPreview != null, model.ReviewIdentity);
        }
        Click("SignalsKey");
        Ensure(model.SignalChart.Series.Count == 2 && model.SignalMetrics.Contains("250 Hz"), model.SignalMetrics);
        Click("ModeKey");
        ui.Capture("accept-audio-spectrum");
        Console.WriteLine("New Studio workspace linked 16 archived records by serial and key, including rollback, error and cancel.");
    }
}
