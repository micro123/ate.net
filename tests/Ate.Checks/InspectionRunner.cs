using Ate;
using Ate.Components;
using Ate.Controls;
using Ate.Outputs;
using Ate.Pcs.Analysis;
using Ate.Runner;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class VisualChecks
{
    internal static void InspectionRunner(string root,string[] args)
    {
        var prior = AppContext.GetData("Ate.ExtensionRoot");
        string directory = Path.Combine(root,"extensions");
        AppContext.SetData("Ate.ExtensionRoot",directory);
        try
        {
            var library = PcsAnalysis.Stage(directory);
            var items = PcsCatalog.All.Select(item => item.Number).ToArray();
            var plan = items.Aggregate(new PcsPlan { Category="B2",Session=new() { Serial="FULL-B2" } },(p,n) => p.SimulateMissing(n));
            var project = plan.Create("FullSuite",items).Upgrade(library).Project;
            var pages = new[] { 11,34 }.Select(n => project.InsertView(project.Blocks.Single(b => b.Id == "pcs"+n),
                new("page"+n,PcsCatalog.Item(n).Title,[]),"group",0,0)).ToArray();
            project = project.WithDisplay(new(pages,[])) with
            {
                Operator=project.Operator with { Checks=["核对序列号和仿真来源"],Review=true }
            };
            var path = RunPackage.Publish(root,project);
            var ordinary = RunPackage.Publish(root,ViewExamples.LoadSweep());
            var data = Path.Combine(root,"workstation");
            RunnerWindow window = null!;
            RunnerModel model = null!;
            using var ui = TestSession.Start("Runner",() =>
            {
                model = new(Application.Current!.Dispatcher,data);
                window = new(model);
                return window.Root;
            },1080,680,backend:BackendKind.Offscreen,initialize:a => a.Theme=RunnerTheme.Value);
            using var bindings = new RunnerBindings(ui.Window,window);
            var deck = window.Find<ViewDeck>("Deck");
            void Tap(string name)
            {
                ui.WaitForIdle();
                var button = window.Find<Button>(name+"Key");
                var r = button.WindowBounds;
                Check(button.Visible && button.IsEnabled && r.Width >= 44 && r.Height >= 44 &&
                    r.Right <= ui.Window.ClientSize.Width && r.Bottom <= ui.Window.ClientSize.Height,
                    name+" inaccessible "+r+" "+model.Status);
                ui.ClickAt(r.X+r.Width/2,r.Y+r.Height/2);
                ui.WaitForIdle();
            }
            void Finish()
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (model.Running && watch.ElapsedMilliseconds < 60000) ui.Pump(15);
                ui.WaitForIdle();
                Check(model.Finished && !model.Running && model.OutputError == "",model.Status+" "+model.OutputError);
            }
            void Shot(string name)
            {
                if (args.Contains("--capture")) OutputPicture(ui,"inspection-runner-"+name);
            }
            model.Load(path);
            ui.WaitForIdle();
            Check(model.Single && model.NeedsCheck && model.HasPages && bindings.Cards.Keys.SequenceEqual(["A"]),
                "single device "+model.Status);
            model["A"].Serial="OTHER";
            Tap("Confirm");
            Check(model.NeedsCheck && !model.Running && model.Status.Contains("序列号"),"serial protection");
            model["A"].Serial=plan.Session.Serial;
            Tap("Confirm");
            Tap("Start");
            Tap("Page");
            Finish();
            Loaded(ui,() => deck.Canvas is { Loading:false });
            Check(model.PcsRows.Length == 2362 && model.Status.Contains("共 60 项") && model.Status.Contains("合格 18") &&
                model.Status.Contains("待复核 42") && model.ReceiptPending && model.CanReport && deck.Conclusion.Contains("待复核"),
                $"summary {model.PcsRows.Length} {model.Status} {deck.Conclusion}");
            var chart = deck.Canvas!.View("group_signal");
            deck.Canvas.View("group_cases").SelectRow("T11-02");
            Loaded(ui,() => !deck.Canvas.Loading);
            Check(chart.Plot.Last == 32999 && deck.Canvas.View("group_readings").Keys.Count > 1,"managed channel "+chart.Text);
            var table = deck.Canvas.View("group_readings").Table;
            Check(table.GetColumnWidth("name") > 165 && table.GetColumnWidth("rule") > 130 &&
                table.ColumnDefinitions!.Sum(c => table.GetColumnWidth(c.Id)) < table.Bounds.Width,"adaptive column widths");
            Shot("detail");
            deck.Pages.SelectedIndex=1;
            ui.WaitForIdle();
            Loaded(ui,() => deck.Canvas!.Page.Id == "page34");
            deck.Canvas!.View("group_conditions").SelectRow("T34-02");
            Loaded(ui,() => !deck.Canvas.Loading);
            Check(deck.Canvas.View("group_charge").Text.Contains("97.00") && deck.Conclusion.Contains("待复核"),"declarative page and overall");
            ui.Window.RequestResize(800,480);
            ui.WaitForIdle();
            Shot("page");
            Tap("Page");
            Check(!model.Viewing && deck.Canvas == null,"close detail");
            var result = (Grid)window.Find<Border>("ResultTable").Child!;
            var grid = (DataGrid<int>)result.Children[0];
            Check(grid.WindowBounds.Width >= 414 && grid.WindowBounds.Height >= 110 && grid.SelectedKey == 0,
                "result grid "+grid.WindowBounds);
            Shot("compact");
            int last = model.PcsRows.Length-1;
            grid.ScrollIntoView(last);
            ui.WaitForIdle();
            var row = grid.GetRealizedItem(last)!.WindowBounds;
            Check(row.Bottom <= grid.WindowBounds.Bottom+1 && row.Y >= grid.WindowBounds.Y+grid.HeaderHeight,"last row "+row);
            ui.ClickAt(row.X+80,row.Y+row.Height/2);
            ui.WaitForIdle();
            Check(grid.SelectedKey == last && ((TextBlock)result.Children[2]).Text == model.PcsRows[last].Rule,"last basis");
            Tap("Monitor");
            Check(model.Monitoring && model.Readings["A"].Length > 0,"measurements "+model.Status);
            Shot("monitor");
            Tap("Monitor");
            Tap("Receipt");
            Check(!model.ReceiptPending && File.Exists(Path.Combine(model.LastDirectory!,"review.json")),"review");
            Tap("Next");
            Check(!model.Finished && model.PcsRows.Length == 0 && model["A"].Serial == "" && model.NeedsCheck && model.CompletedOutputs == null,"clear batch");
            AppContext.SetData("Ate.ExtensionRoot",Path.Combine(root,"uninstalled"));
            model.Load(path);
            ui.WaitForIdle();
            Check(!model.Loaded && !model.HasPages && model.Status.Contains("pcs.analysis") && deck.Canvas == null,"missing dependency "+model.Status);
            model.Load(ordinary);
            ui.WaitForIdle();
            Check(model.Loaded && !model.Single && bindings.Cards.Keys.SequenceEqual(["A","B","C","D"]) &&
                !window.Find<Border>("ResultTable").Visible && !window.Find<TextBlock>("PcsProfile").Visible,"return to ordinary");
            model["A"].Serial="SIM-A"; model["B"].Serial="SIM-B"; model["C"].Serial="SIM-C"; model["D"].Serial="SIM-D";
            if (model.NeedsCheck) Tap("Confirm");
            Tap("Start");
            Finish();
            Check(model["A"].State.Contains("合格") && model["D"].State.Contains("超限") && model.Readings.Count == 4 &&
                model.CompletedOutputs!.Snapshots.All(s => !s.Identity.Instance.StartsWith("pcs")),"four ordinary slots "+model.Status);
            Console.WriteLine("B2 60 items / 2362 rows, 1080 and 800 px, replay, signed review, missing module and return to four ordinary stations passed");
        }
        finally { AppContext.SetData("Ate.ExtensionRoot",prior); }
    }
}
