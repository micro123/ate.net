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
        model["A"].Serial="PAGE-A"; model["B"].Serial="PAGE-B"; model["C"].Serial="PAGE-C"; model["D"].Serial="PAGE-D";
        ui.WaitForIdle();
        Check(key.Visible && !key.IsEnabled && model.NeedsCheck,"page never bypasses confirmation");
        CheckIcon(key, "dashboard");
        Click(window.Find<Button>("ConfirmKey"));
        Click(window.Find<Button>("StartKey"));
        Click(key);
        Loaded(ui,() => deck.Canvas?.Source("stationA_v1") != null && !deck.Canvas.Loading);
        CheckIcon(key, "home");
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
            CheckIcon(receipt, "inspection");
            CheckIcon(key, "home");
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
        var rawSource=EfficiencyLibrary.Example(twice:true).WithDisplay(null);
        rawSource=rawSource with { Blocks=[rawSource.Blocks[0] with { Title=new string('电',62)+"😀" },rawSource.Blocks[1]] };
        var plain=RunPackage.Publish(root,rawSource);
        model.Load(plain);
        ui.WaitForIdle();
        Check(key.Visible && key.Text=="公开结果" && !key.IsEnabled && model.DisplayPages.Length==2 &&
            model.DisplayPages[0].Name.EndsWith("…") && !char.IsSurrogate(model.DisplayPages[0].Name[^2]) &&
            model.Package!.Visual!.Display==null,"ephemeral raw pages without changing project");
        model["A"].Serial="RAW-A"; model["B"].Serial="RAW-B"; model["C"].Serial="RAW-C"; model["D"].Serial="RAW-D";
        Click(window.Find<Button>("StartKey"));
        Loaded(ui,() => model.Finished && !model.Running);
        Click(key);
        deck.Pages.SelectedIndex=1;
        deck.Stations.SelectedIndex=3;
        Loaded(ui,() => deck.Canvas?.Source("raw")?.Identity is { Instance:"retest",Station:"D" });
        var raw=deck.Canvas!.View("raw");
        Check(raw.Keys.SequenceEqual(["chargeMax","dischargeMax","verdict","cases"]) && deck.Conclusion.Contains("RAW-D"),
            "default record and station verdict");
        if (args.Contains("--capture")) OutputPicture(ui,"raw-record");
        void Open(string key)
        {
            raw.SelectRow(key);
            Click(raw.OpenItem);
        }
        Open("cases");
        Open("T34-02");
        Open("Pdc");
        Loaded(ui,() => !deck.Canvas!.Loading);
        Check(raw.Chart.Visible && raw.Footnote.Text.Contains("T34-02") && raw.Plot.Last==2999 &&
            raw.Footnote.WindowBounds.Bottom<=deck.Area.WindowBounds.Bottom && raw.Plot.WindowBounds.Height>100,
            "drill down without custom pages "+raw.Text);
        if (args.Contains("--capture")) OutputPicture(ui,"raw-channel");
        deck.Stations.SelectedIndex=1;
        ui.WaitForIdle();
        Check(!raw.Chart.Visible && raw.Selected==null && !raw.BackItem.Visible && deck.Conclusion.Contains("RAW-B"),
            "drop nested record on station switch");
        Click(key);
        Check(!model.Viewing && key.Text=="公开结果","return to no-page workflow");
        Click(window.Find<Button>("NextKey"));
        Check(model.CompletedOutputs==null && !key.IsEnabled,"no stale raw results");
        Console.WriteLine("Runner overview/detail, raw record drill-down, live freeze, review and fixed commands at 800 and 1080 passed");
    }
}
