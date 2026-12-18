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
    internal static void EfficiencyWorkspace(string root,string[] args)
    {
        using (var app = new PcsWorkspace(root))
        {
            var desk = app.Desk;
            app.Page("产品模板");
            app.Choose("Board","PCS · 效率组件与功率趋势");
            Check(desk.Project.Pcs == null && desk.Project.Libraries!.Length == 1,"efficiency example");
            app.Button("Run");
            Check(desk.Pending.Wait(20000),"efficiency timeout");
            Loaded(app.Ui,() => !desk.Busy && desk.Designer?.Preview.SelectedIndex == 3);
            var canvas = desk.DesignCanvas!;
            canvas.View("power_conditions").SelectRow("T34-02");
            Loaded(app.Ui,() => !canvas.Loading);
            canvas.Move("power_dcTrend",960);
            app.Ui.WaitForIdle();
            var trend = canvas.View("power_dcTrend");
            Check(trend.Plot.First == 900 && trend.Plot.Last == 1050 && trend.Tag.Text == "97.189 kW" &&
                trend.CursorText.Text == "游标  192 s" && canvas.View("power_conditions").Table.ColumnDefinitions!.Count == 6,
                "Studio partial channel " + trend.Text);
            if (args.Contains("--capture")) OutputPicture(app.Ui,"efficiency-studio");
            string library = Path.Combine(root,"pcs.atelib");
            app.Page("工程引用");
            desk.ExportLibrary = _ => library;
            app.Choose("Inspector","导出锁定版本");
            app.Button("New");
            app.Page("工程引用");
            desk.ChooseLibraries = () => [library];
            app.Choose("Tools","添加引用");
            app.Choose("Inspector","添加到序列");
            app.Choose("Inspector","载入仿真工况");
            app.Choose("Inspector","插入配套视图");
            Check(desk.Project.Tables is [{ Records.Length:6 }] && desk.Project.Display?.Pages[0].Views.Length == 5,
                "author efficiency in blank project " + desk.Status);
            VisualRun.Check(desk.Project);
        }
        var plan = new PcsPlan().SimulateMissing(34);
        var duplicate = plan with { Cases=[..plan.Cases,plan.Cases[1] with { Id="extra",Capture=null }] };
        var project = EfficiencyLibrary.Example(duplicate);
        var path = RunPackage.Publish(root,project);
        RunnerModel model = null!;
        RunnerWindow window = null!;
        using var ui = TestSession.Start("Runner",() =>
        {
            model = new(Application.Current!.Dispatcher,Path.Combine(root,"stations"));
            window = new(model);
            return window.Root;
        },1080,680,backend:BackendKind.Offscreen,initialize:app => app.Theme=RunnerTheme.Value);
        using var bindings = new RunnerBindings(ui.Window,window);
        void Click(Control control)
        {
            ui.WaitForIdle();
            var r = control.WindowBounds;
            ui.ClickAt(r.X+r.Width/2,r.Y+r.Height/2);
            ui.WaitForIdle();
        }
        var deck = window.Find<ViewDeck>("Deck");
        model.Load(path);
        model["A"].Serial="EFF-A"; model["B"].Serial="EFF-B"; model["C"].Serial="EFF-C"; model["D"].Serial="EFF-D";
        ui.WaitForIdle();
        Click(window.Find<Button>("StartKey"));
        Loaded(ui,() => !model.Running && model.Finished);
        Click(window.Find<Button>("PageKey"));
        Loaded(ui,() => deck.Canvas != null && !deck.Canvas.Loading);
        var table = deck.Canvas!.View("power_conditions");
        table.Filter="放电";
        Check(table.Keys.Count == 3 && deck.Conclusion.Contains("待复核") && deck.Conclusion.Contains("重复工况") &&
            deck.Locate.Visible && deck.Canvas.View("power_discharge").Text.Contains("97.00") &&
            !deck.Canvas.View("power_charge").Text.Contains("97.00"),"filtered review with hidden duplicate " + deck.Conclusion);
        if (args.Contains("--capture")) OutputPicture(ui,"efficiency-filtered");
        Click(deck.Locate);
        Check(table.Keys.SequenceEqual(["T34-02","extra"]),"locate duplicate");
        Click(deck.Locate);
        Check(table.Keys.Count == 3 && table.Filter == "放电","restore filter");
        ui.Window.RequestResize(800,480);
        ui.WaitForIdle();
        Check(deck.Locate.WindowBounds.Right <= 800 && deck.Decision.WindowBounds.Bottom < deck.Area.WindowBounds.Y &&
            deck.Area.WindowBounds.Bottom < window.Find<Button>("PageKey").WindowBounds.Y+1,"compact layout");
        if (args.Contains("--capture")) OutputPicture(ui,"efficiency-800");
        Console.WriteLine("Studio authoring, real cursor, Runner filtered review and duplicate locator passed");
    }
}
