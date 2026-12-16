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
        if (args.Contains("--capture"))
        {
            using var file = File.Create("build/validation/pcs-runner.png");
            PngImage.Write(file, (int)ui.Window.PixelSize.Width, (int)ui.Window.PixelSize.Height, ui.Screenshot());
        }
        model.AcceptResults();
        model.Load(RunPackage.Publish(root, VisualExamples.LoadSweep()));
        ui.WaitForIdle();
        Check("ABCD".All(id => view.Find<Grid>("Slot"+id).Visible) && !view.Find<TextBlock>("PcsProfile").Visible,
            "restore four visible slots");
    }
}
