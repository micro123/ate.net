using Ate;
using Ate.Components;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    internal static void ConditionAuthoring(string root,string[] args)
    {
        using var app=new PcsWorkspace(root);
        var desk=app.Desk;
        var ui=app.Ui;
        void Step(string name) => app.Choose("Tools",name);
        void Action(string name) => app.Choose("Inspector",name);
        IEnumerable<Control> Fields()
        {
            var children=app.Panel("Board").Children;
            var nested=children.OfType<Panel>().SelectMany(p => p.Children);
            var inputs=children.Concat(nested).ToArray();
            return inputs.Concat(inputs.OfType<Grid>().SelectMany(g => g.Children));
        }
        TextBox Field(string name) => Fields().OfType<TextBox>().Single(b => b.AccessibleName == name);
        ComboBox Select(string name) => Fields().OfType<ComboBox>().Single(b => b.AccessibleName == name);
        void Shot(string name)
        {
            ui.WaitForIdle();
            if (args.Contains("--capture")) OutputPicture(ui,"rules-"+name);
        }
        var frozen=desk.Project.Digest();
        string file=Path.Combine(root,"local.atelib");
        desk.ExportLibrary=_ => file;
        app.Page("工程引用");
        Step("新建工况组件");
        Field("包标识").Text="demo.grid";
        Field("条款编号").Text="E01";
        Field("节点名称").Text="模拟功率复核";
        Field("maxDc").Text="500";
        Action("导出组件包");
        Check(!File.Exists(file) && desk.Status.Contains("上限"),"invalid default "+desk.Status);
        Field("maxDc").Text="920";
        Step("工况匹配");
        Check(Field("匹配 period").Text == "200","period");
        Field("匹配 period").Text="0";
        Step("统计窗口");
        Check(desk.Status.Contains("采样周期"),"negative duration "+desk.Status);
        Field("匹配 period").Text="200";
        Select("取中点 1").SelectedIndex=0;
        Step("统计窗口");
        Check(desk.Status.Contains("重复"),"duplicate grid "+desk.Status);
        Step("重置本页输入");
        Step("统计窗口");
        Field("终点 meanPdc").Text="600001";
        Action("应用并检查");
        Check(desk.Status.Contains("窗口"),"excess window "+desk.Status);
        Field("终点 meanPdc").Text="300000";
        Field("起点 meanPdc").Text="60000";
        Shot("window");
        Step("分组计算");
        Shot("formula");
        Select("chargeMax eta 运算").SelectedIndex=0;
        Action("应用并检查");
        Check(desk.Status.Contains("分组结果"),"output unit "+desk.Status);
        Step("重置本页输入");
        Select("chargeMax input 运算").SelectedIndex=1;
        var add=Fields().OfType<Button>().First(b => b.Text.Contains("添加运算"));
        app.Click(add);
        Check(Select("chargeMax term1 运算").SelectedIndex == 0,"add term");
        app.Click(Fields().OfType<Button>().First(b => b.Text.Contains("移除末个")));
        Step("有效性检查");
        Field("上界 eta").Text="0";
        Select("上界关系 eta").SelectedIndex=1;
        Action("应用并检查");
        Check(desk.Status.Contains("有效性范围"),"empty interval "+desk.Status);
        Step("重置本页输入");
        Step("归约与限值");
        Select("极值 chargeMax").SelectedIndex=1;
        Check(Field("名称 chargeMax").Text == "最小充电效率","automatic title");
        Action("应用并检查");
        Action("导出组件包");
        var changed=ComponentLibrary.Read(file).Nodes[0];
        File.Delete(file);
        Check(changed.View!.Views.Single(v => v.Id=="charge").Title=="最小充电效率" &&
            changed.Outputs[0].Type.Field("chargeMax").Title=="最小充电效率","title and reporting follow reduction");
        Step("撤销上次应用");
        Field("限值 B2").Text="98";
        ui.Window.RequestResize(1024,600);
        Shot("compact");
        Action("用仿真工况试算");
        Check(desk.Pending.Wait(15000),"trial timeout");
        ui.WaitForIdle();
        Check(desk.DesignCanvas != null && desk.Project.Digest() == frozen &&
            app.Panel("Inspector").Children.OfType<TextBlock>().Any(t => t.Text.Contains("超限")),"temporary trial "+desk.Status);
        ui.Window.RequestResize(1440,900);
        Select("配套视图").SelectedIndex=0;
        ui.WaitForIdle();
        Check(desk.DesignCanvas == null && app.Panel("Inspector").Children.OfType<TextBlock>()
            .Any(t => t.Text.Contains("超限")),"preview removed without recalculation");
        Select("配套视图").SelectedIndex=1;
        ui.WaitForIdle();
        var canvas=desk.DesignCanvas!;
        canvas.View("conditions").SelectRow("T34-02");
        Loaded(ui,() => !canvas.Loading);
        Check(canvas.View("charge").Text.Contains("97.19") && canvas.View("discharge").Text.Contains("97.00"),
            "custom calculation "+canvas.View("charge").Text);
        CheckBox Preference() => Fields().OfType<CheckBox>().Single(c => c.AccessibleName=="优先使用配套视图");
        Preference().IsChecked=true;
        Action("应用并检查");
        Check(Preference().IsChecked && app.Panel("Inspector").Children.OfType<TextBlock>()
            .Any(t => t.Text.Contains("超限")),"view preference keeps trial");
        Shot("trial");
        Action("导出组件包");
        var library=ComponentLibrary.Read(file);
        var program=library.Nodes.Single().Conditions!;
        Check(library.Id=="demo.grid" && library.Nodes.Single().UseViewByDefault && program.Groups[0].Steps.Length == 2 && program.Groups[0].Rule.Contains('−') &&
            program.Limits.Single(l => l.Choice=="B2").Limit==98 && !File.ReadAllText(file).Contains("T34-"),
            "definition only");
        Action("加入工程引用");
        Check(desk.Project.Libraries!.Single().Pin == library.Pin(),"lock");
        Action("添加到序列");
        Action("载入仿真工况");
        app.Page("视图设计");
        var palette=(Panel)app.Panel("Tools").Children.OfType<Border>().Single(b => b.Child is Panel).Child!;
        Check(palette.Children.OfType<Button>().First().Text.Contains("默认组合"),"prefer the declared template");
        var record=palette.Children.OfType<Button>().Single(b => b.Text.Contains("字段详情"));
        app.View("Tools").BringIntoView(record);
        app.Click(record);
        Check(desk.Project.Display!.Pages.Single().Views is [{ View:"record", Origin:null }],
            "an explicit base view overrides the template");
        app.Button("Undo");
        TreeView<string> Tree() => app.Panel("Tools").Children.OfType<TreeView<string>>().Single();
        var tree=Tree();
        tree.SelectedKey=".";
        Check(ui.Context.TryFocus(tree),"focus root");
        ui.PressKey(Key.Enter);
        ui.WaitForIdle();
        Check(desk.Project.Display!.Pages.Single().Views.Length==5,"root keyboard shortcut applies template");
        app.Button("Undo");
        tree=Tree();
        app.View("Tools").BringIntoView(tree);
        tree.SelectedKey=".";
        tree.ScrollIntoView(tree.SelectedIndex);
        ui.WaitForIdle();
        var from=((ContainerControl)tree.GetRealizedItem(tree.SelectedIndex)!).Children.Single().WindowBounds;
        var to=desk.DesignCanvas!.WindowBounds;
        ui.Drag(from.X+from.Width/2,from.Y+from.Height/2,to.X+to.Width/2,to.Y+to.Height/2,steps:12);
        ui.WaitForIdle();
        var project=desk.Project;
        var group=project.Display!.Pages.Single().Views;
        Check(group.All(v => v.Origin?.Package=="demo.grid" && v.Binding.Source.Instance==project.Blocks.Single().Id) &&
            group[^1].Binding.Rows!.Single().SelectedBy==group[^2].Id,"drag preserves template origin and row links");
        Check(project.Tables!.Single().Parameters.Single(p => p.Parameter=="maxDc").Expected.Number == 920 &&
            project.Display!.Pages.Single().Views.Length==5,"new inputs "+desk.Status);
        File.Delete(file);
        var package=RunPackage.Open(RunPackage.Publish(root,project));
        Check(package.Visual!.Libraries!.Single().Content.Nodes.Single().UseViewByDefault &&
            package.Visual.Display!.Pages.Single().Views.Length==5,"default and resolved layout frozen separately");
        var batch=package.RunAsync(root,"ABCD".Select(c => new StationInput(c.ToString(),"LOCAL-"+c)).ToArray(),default).Result;
        foreach (var run in batch.Results)
        {
            var entry=new RunArchive(root).ReadAsync(new(batch.Id,run.StationRunId)).Result;
            var result=VisualOutputs.History(entry).Snapshots.Single(s => s.Identity.Output=="result");
            var lines=ComponentLine.Read(run.Steps.Single(s => s.Outputs.ContainsKey("component")).Outputs);
            Check(lines.Single(l => l.Key == "meanPdc/T34-01").Rule.Contains("[60000, 300000) ms") &&
                lines.Single(l => l.Key == "eta/T34-02").Rule.Contains('−'),"window and expression in archive");
            var value=result.Root.Field("chargeMax").Field("value").Value!.Number;
            Check(entry.IntegrityVerified && entry.ReportVerified && Math.Abs(value-97.097/99.9*100)<1e-9 &&
                run.Verdict == TestVerdict.Fail && ClauseSummary.Read(run) is [{ Clause:"E01",Verdict:TestVerdict.Fail }],
                "custom results persisted");
        }
        app.Page("工程引用");
        Action("另存为本地组件");
        Field("节点名称").Text="复用";
        Action("应用并检查");
        Step("撤销上次应用");
        Check(Field("节点名称").Text=="模拟功率复核" && desk.Project==project,"rollback without changing lock");
        Console.WriteLine("No-code matching, windows, arithmetic, validation, limits, sample trial and four-station published library passed");
    }
}
