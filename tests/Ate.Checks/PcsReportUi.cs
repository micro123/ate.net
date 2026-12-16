using Ate.Visual;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;

internal static partial class VisualChecks
{
    private static void PcsReportUi(PcsWorkspace app, string root, string[] args)
    {
        var desk = app.Desk;
        var project = new PcsPlan().SimulateMissing(34).SimulateMissing(35).Create("PowerReport",[34,35]);
        string file = Path.Combine(root,"preview-pcs.atevis");
        project.Save(file);
        app.Open(file);
        app.Page("报告");
        Button Tool(string name) => app.Panel("Tools").Children.OfType<Button>().Single(b => b.Text.EndsWith(name));
        var a = Tool("试验条件").WindowBounds;
        var b = Tool("仪器与校准").WindowBounds;
        app.Ui.Drag(a.X + 60,a.Y + 16,b.X + 60,b.Y + 16,steps:8);
        app.Ui.WaitForIdle();
        Check(desk.Project.Template!.PcsSections![0].Key == "instruments","drag section "+desk.Status);
        app.Click(Tool("工况与记录"));
        Check(desk.Project.Template.PcsSections![2].Visible == false,"hide section");
        app.Button("Undo");
        Check(desk.Project.Template.PcsSections![2].Visible,"undo section");
        var options = app.Panel("Inspector").Children.OfType<ComboBox>().ToArray();
        options[1].SelectedIndex = 1;
        options[2].SelectedIndex = Array.IndexOf(PcsCapture.Channels.Keys.ToArray(),"Pac")+1;
        app.Choose("Inspector","应用模板");
        Check(desk.Project.Template.Plots is { AllCases: true, Channel:"Pac" },"apply chart range");
        app.Button("Run");
        void Wait()
        {
            Check(desk.Pending.Wait(15000), "PCS report timeout");
            app.Ui.WaitForIdle();
        }
        Wait();
        Panel Preview() => app.Panel("Board");
        var chart = Preview().Children.OfType<CartesianChart>().SingleOrDefault();
        Check(chart?.Data?.Series.Single().Id == "Pac","report chart " + desk.Status);
        var controls = Preview().Children.OfType<Grid>().SelectMany(g => g.Children).OfType<ComboBox>().ToArray();
        controls[0].SelectedIndex = 8;
        app.Ui.WaitForIdle();
        Check(chart!.Data?.Series.Count == 1 && Preview().Children.OfType<TextBlock>().Any(t=>t.Text.Contains("3000 点")), "switch case");
        app.View("Inspector").VerticalOffset = 0;
        if (args.Contains("--capture")) app.Capture("pcs-report");
        var loss = Preview().Children.OfType<Grid>().SelectMany(g => g.Children).OfType<Button>().Single(x => x.Text.EndsWith("损耗"));
        app.View("Board").BringIntoView(loss);
        app.Click(loss);
        Check(Preview().Children.OfType<Grid>().First().Children.OfType<TextBlock>().Any(t => t.Text.Contains("第 3 / 7 页")),"jump to clause");
        app.Choose("Board","返回条款总览");
        string path = Path.Combine(root,"report-final.html");
        desk.ChoosePreviewPath = () => path;
        app.Choose("Inspector","导出打印版 HTML");
        Wait();
        Check(File.Exists(path) && File.ReadAllText(path).Split("<figure>").Length == 16,"all curves " + desk.Status);
        app.Page("运行历史");
        void History()
        {
            Check(desk.HistoryPending.Wait(15000),"PCS history timeout");
            app.Ui.WaitForIdle();
        }
        app.Choose("Tools","查询");
        History();
        app.Click(Preview().Children.OfType<Button>().Single());
        History();
        var selector = app.Panel("Inspector").Children.OfType<ComboBox>().Last();
        selector.SelectedIndex = 2;
        app.Ui.WaitForIdle();
        string copy = Path.Combine(root,"history-pcs.html");
        desk.ChoosePreviewPath = () => copy;
        app.Choose("Inspector","导出归档报告");
        Wait();
        Check(File.Exists(copy) && File.ReadAllText(copy) == File.ReadAllText(path),"regenerate verified HTML " + desk.Status);
        string csv = Path.Combine(root,"history-pcs.csv");
        desk.ChooseRecording = _ => csv;
        app.Choose("Inspector","导出工况 CSV");
        History();
        Check(File.ReadLines(csv).Count() == 3001,"reexport from history");
    }
}
