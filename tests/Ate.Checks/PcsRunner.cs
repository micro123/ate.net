using Ate;
using Ate.Runner;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class VisualChecks
{
    private static void PcsRunner(string root, string[] args)
    {
        var project = Laboratory().SimulateMissing(34).Create("Single", [34]);
        project = project with { Operator = project.Operator with { Checks = ["核对设备编号和来源"], Review = true } };
        string path = RunPackage.Publish(root, project);
        var package = RunPackage.Open(path);
        Check(package.Operation.Order == "A" && package.Operation.Caption.Contains("PCS"), "single station");
        string serial = project.Pcs!.Session.Serial;
        string host = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Ate.Runner.exe" : "Ate.Runner");
        using (var runner = new RunnerClient(Path.Combine(root, "pcs-session"), host))
        {
            Check(runner.Load(path) is { Order: "A", Serials.Length: 1 }, "one station on load");
            runner.Request("scan", serials: [serial,"2","3","4"], expected:false);
            runner.Request("scan", serials: ["wrong"], expected:false);
            runner.Request("scan", serials: [serial]);
            runner.Request("start", expected:false);
            runner.Request("confirm");
            runner.Request("start");
            var result = runner.Request("wait");
            Check(result.ReceiptPending && result.States.Single().StartsWith("合格"), "single result " + result.Status);
            runner.Next();
            Check(runner.Request("status") is { Serials.Length: 1, NeedsCheck: true }, "reset single");
            var legacy = runner.Load(RunPackage.Publish(root, VisualExamples.LoadSweep()));
            Check(legacy.Order == "ABCD" && legacy.Serials.Length == 4, "legacy four restored");
            runner.Request("scan", serials: [serial], expected:false);
        }
        RunnerWindow view = null!;
        RunnerModel model = null!;
        using var ui = TestSession.Start("PCS Runner", () =>
        {
            model = new(Application.Current!.Dispatcher, Path.Combine(root, "pcs-window"));
            view = new(model);
            return view.Root;
        }, 1080, 680, backend: BackendKind.Offscreen, initialize: app => app.Theme = RunnerTheme.Value);
        using var bindings = new RunnerBindings(ui.Window, view);
        model.Load(path);
        model.SerialA = serial;
        ui.WaitForIdle();
        Check(view.Find<Grid>("SlotA").Visible && "BCD".All(id => !view.Find<Grid>("Slot"+id).Visible), "hidden serial slots");
        model.ConfirmStep();
        model.Start();
        Check(model.Pending.Wait(15000), "single runner timeout");
        ui.WaitForIdle();
        Check(model.Finished && model.ReceiptPending && model.StateA.StartsWith("合格"), model.Status);
        Check(model.Status.Contains("共 1 项") && model.Status.Contains("合格 1"), "summary counts clauses " + model.Status);
        var body = (Grid)view.Find<Border>("ResultTable").Child!;
        var rows = (DataGrid<int>)body.Children[0];
        Check(model.PcsRows.Length > 20 && model.PcsRows[0].Status == "合格" &&
              model.PcsRows[^1].Status == "仅记录", "status priority");
        rows.SelectedKey = model.PcsRows.Length - 1;
        ui.WaitForIdle();
        Check(((TextBlock)body.Children[2]).Text == model.PcsRows[^1].Rule, "selected rule");
        rows.SelectedKey = 0;
        foreach (int width in new[] { 1080, 800 })
        {
            if (width == 800) ui.Window.RequestResize(800, 480);
            ui.WaitForIdle();
            Check(rows.WindowBounds.Width >= 414 && rows.WindowBounds.Height >= 110 &&
                view.Find<TextBlock>("Brand").WindowBounds.Height < 40 &&
                view.Find<TextBox>("InputA").WindowBounds.Right < rows.WindowBounds.X,
                $"result table bounds {rows.WindowBounds}");
            if (!args.Contains("--capture")) continue;
            using var file = File.Create($"build/validation/pcs-runner{(width == 800 ? "-small" : "")}.png");
            PngImage.Write(file, (int)ui.Window.PixelSize.Width, (int)ui.Window.PixelSize.Height, ui.Screenshot());
        }
        model.AcceptResults();
        var pending = new PcsPlan().Create("Pending",[1,2]);
        model.Load(RunPackage.Publish(root,pending));
        model.SerialA = "REVIEW-01";
        model.Start();
        Check(model.Pending.Wait(15000),"pending runner");
        ui.WaitForIdle();
        Check(model.Status.Contains("共 2 项") && model.Status.Contains("待复核 2") && model.StateA.Contains("待复核"),
            "pending project summary " + model.Status);
        if (args.Contains("--sample"))
        {
            model.Load(Path.GetFullPath("build/validation/pcs/PCS-Simulation-v1.atepkg"));
            model.SerialA = "SIM-ALL";
            model.Start();
            Check(model.Pending.Wait(60000), "full runner timeout");
            ui.WaitForIdle();
            Check(model.Finished && model.CanReport && model.StateA.Contains("待复核") &&
                model.Status.Contains("共 60 项") && model.Status.Contains("合格 18") &&
                model.Status.Contains("超限 0") && model.Status.Contains("待复核 42") && model.PcsRows.Length > 2000,
                $"full result {model.Status} {model.PcsRows.Length} rows");
            var full = (Grid)view.Find<Border>("ResultTable").Child!;
            var grid = (DataGrid<int>)full.Children[0];
            Check(grid.WindowBounds.Height >= 110 && grid.SelectedKey == 0, "first result " + grid.WindowBounds);
            if (args.Contains("--capture"))
            {
                using var file = File.Create("build/validation/pcs-runner-full.png");
                PngImage.Write(file, (int)ui.Window.PixelSize.Width, (int)ui.Window.PixelSize.Height, ui.Screenshot());
            }
            int last = model.PcsRows.Length - 1;
            grid.ScrollIntoView(last);
            ui.WaitForIdle();
            var bounds = grid.GetRealizedItem(last)!.WindowBounds;
            Check(bounds.Bottom <= grid.WindowBounds.Bottom + 1 && bounds.Y >= grid.WindowBounds.Y + grid.HeaderHeight,
                "last row " + bounds);
            ui.ClickAt(bounds.X + 96, bounds.Y + bounds.Height / 2);
            ui.WaitForIdle();
            Check(grid.SelectedKey == last && ((TextBlock)full.Children[1]).Text.Contains(model.PcsRows[last].Label) &&
                ((TextBlock)full.Children[2]).Text == model.PcsRows[last].Rule, "selected final recording");
        }
        model.Load(RunPackage.Publish(root, VisualExamples.LoadSweep()));
        ui.WaitForIdle();
        Check("ABCD".All(id => view.Find<Grid>("Slot"+id).Visible) && !view.Find<TextBlock>("PcsProfile").Visible &&
            !view.Find<Border>("ResultTable").Visible && view.Find<ScrollViewer>("LegacyDetails").Visible,
            "restore four visible slots");
    }
}
