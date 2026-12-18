using Ate.Runner;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class VisualChecks
{
    private static void CheckDashboard(string root, string package)
    {
        RunnerWindow view = null!;
        RunnerModel model = null!;
        using var ui = TestSession.Start("Runner", () =>
        {
            model = new(Application.Current!.Dispatcher, Path.Combine(root, "card-runner"));
            view = new(model);
            return view.Root;
        }, 1280, 720, backend: BackendKind.Offscreen, initialize: app => app.Theme = RunnerTheme.Value);
        using var bindings = new RunnerBindings(ui.Window, view);
        model.Load(package);
        ui.WaitForIdle();
        var host = view.Find<Border>("Dashboard");
        TextBlock Card() => (TextBlock)((Grid)host.Child!).Children.OfType<Border>().Single().Child!;
        Check(host.Visible && Card().Text.Contains("复核 D    等待"), "load card " + model.Status);
        var tile = model.Package!.Visual!.Dashboard.Single();
        Reject(() => DashboardLayout.Validate([tile, tile]));
        Reject(() => DashboardLayout.Validate([tile with { X = -1 }]));
        model["A"].Serial = "CARD-A";
        model["B"].Serial = "CARD-B";
        model["C"].Serial = "CARD-C";
        model["D"].Serial = "CARD-D";
        model.Start();
        Check(Card().Text.Contains("运行中"), "card run " + model.Status);
        Check(model.Pending.Wait(15000), "dashboard timeout");
        ui.WaitForIdle();
        Check(Card().Text.Contains("超限") && model["A"].State.StartsWith("合格"), "live card " + model.Status);
        ui.Window.RequestResize(800, 480);
        ui.WaitForIdle();
        Check(Card().WindowBounds.Width > 0 && Card().WindowBounds.Right <= host.WindowBounds.Right &&
            Card().Text.Contains("超限"), "compact dashboard");
    }
}
