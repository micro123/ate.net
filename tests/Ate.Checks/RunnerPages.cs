using Ate;
using Ate.Controls;
using Ate.Outputs;
using Ate.Runner;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class VisualChecks
{
    private static void RunnerPages(string root,string[] args)
    {
        var demo = ViewExamples.LoadSweep();
        var project = demo with
        {
            Operator = demo.Operator with { Review=true,Checks=["确认仿真工位"] },
            Blocks = [..demo.Blocks,new("wait",BlockKind.Wait,"等待稳定","amps",Value:500)]
        };
        var path = RunPackage.Publish(root,project);
        RunnerModel model = null!;
        RunnerWindow window = null!;
        using var ui = TestSession.Start("Runner",() =>
        {
            model = new(Application.Current!.Dispatcher,Path.Combine(root,"runner-pages"));
            window = new(model);
            return window.Root;
        },1080,680,backend:BackendKind.Offscreen,initialize:app => app.Theme = RunnerTheme.Value);
        using var bindings = new RunnerBindings(ui.Window,window);
        void Click(Control key)
        {
            ui.WaitForIdle();
            var box = key.WindowBounds;
            Check(key.IsEffectivelyVisible && key.IsEnabled && box.Height > 0 && box.Width > 0,"key not available " + key.Name);
            ui.ClickAt(box.X+box.Width/2,box.Y+box.Height/2);
            ui.WaitForIdle();
        }
        var deck = window.Find<ViewDeck>("Deck");
        var key = window.Find<Button>("PageKey");
        model.Load(path);
        model.SerialA="PAGE-A"; model.SerialB="PAGE-B"; model.SerialC="PAGE-C"; model.SerialD="PAGE-D";
        ui.WaitForIdle();
        Check(key.Visible && !key.IsEnabled && model.NeedsCheck,"page never bypasses confirmation");
        Click(window.Find<Button>("ConfirmKey"));
        Click(window.Find<Button>("StartKey"));
        Click(key);
        Loaded(ui,() => deck.Canvas?.Source("stationA_v1") != null && !deck.Canvas.Loading);
        Check(model.Viewing && !model.Monitoring && model.Running && deck.Canvas!.Page.Views.Length == 16,
            "running station overview");
        Click(deck.Freeze);
        Loaded(ui,() => model.Finished && !model.Running);
        Check(deck.Frozen && model.ReceiptPending && deck.Conclusion.Contains("合格") &&
            deck.Conclusion.Contains("冻结"),"host keeps whole verdict even while frozen " + deck.Conclusion + " " + model.Status);
        Click(deck.Freeze);
        Loaded(ui,() => !deck.Canvas!.Loading);
        Check(deck.Canvas!.View("stationD_v1").Text.Contains("4.920 V"),"overview D " + deck.Canvas.View("stationD_v1").Text);
        if (args.Contains("--capture")) OutputPicture(ui,"runner-overview");
        deck.Pages.SelectedIndex=1;
        deck.Stations.SelectedIndex=3;
        Loaded(ui,() => !deck.Canvas!.Loading);
        Check(deck.Conclusion.Contains("超限") && deck.Conclusion.Contains("PAGE-D") &&
            deck.Canvas!.View("cursor").Reading.Text == "4.920 V","station D detail " + deck.Conclusion);
        deck.Calls.SelectedIndex=1;
        Loaded(ui,() => !deck.Canvas!.Loading);
        Check(deck.Canvas.View("latest").Instrument.Value.Text == "5.010 V" && deck.Conclusion.Contains("超限"),
            "earlier invocation and current full outcome " + deck.Conclusion);
        deck.Calls.SelectedIndex=0;
        Loaded(ui,() => !deck.Canvas!.Loading);
        foreach (int width in new[] {1080,800})
        {
            int height = width == 800 ? 480 : 680;
            ui.Window.RequestResize(width,height);
            ui.WaitForIdle();
            var area = deck.Area.WindowBounds;
            var receipt = window.Find<Button>("ReceiptKey");
            Check(area.Height > 200 && deck.Decision.WindowBounds.Bottom < area.Y &&
                receipt.WindowBounds.Y >= area.Bottom && receipt.WindowBounds.Bottom <= height &&
                key.WindowBounds.Right < width && deck.Canvas!.View("latest").WindowBounds.Width > 225 &&
                deck.Canvas.View("latest").Instrument.Value.Text == "4.920 V",
                "fixed outcome and workflow " + width + " " + area + " " + receipt.WindowBounds);
            if (args.Contains("--capture")) OutputPicture(ui,"runner-"+width);
            deck.Area.ScrollToBottom();
            ui.WaitForIdle();
            Check(deck.Canvas!.View("alerts").WindowBounds.Bottom <= area.Bottom + 2 &&
                deck.Decision.WindowBounds.Bottom < area.Y,"scroll to alerts " + area + " " + deck.Canvas.View("alerts").WindowBounds);
            deck.Area.ScrollToTop();
        }
        Click(key);
        Check(!model.Viewing && model.ReceiptPending && deck.Canvas == null,"return to workflow");
        Click(window.Find<Button>("ReceiptKey"));
        Click(window.Find<Button>("NextKey"));
        Check(!model.Finished && !model.Viewing && !key.IsEnabled && model.CompletedOutputs == null,"next batch clears values");
        model.Load(RunPackage.Publish(root,VisualExamples.LoadSweep()));
        ui.WaitForIdle();
        Check(!key.Visible && !model.HasPages,"legacy workflow unchanged");
        Console.WriteLine("Runner overview/detail, live freeze, review and fixed commands at 800 and 1080 passed");
    }
}
