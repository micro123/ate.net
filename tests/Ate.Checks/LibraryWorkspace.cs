using Ate;
using Ate.Components;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;

internal static partial class VisualChecks
{
    internal static void LibraryWorkspace(string root,string[] args)
    {
        using var app = new PcsWorkspace(root);
        var desk = app.Desk;
        var ui = app.Ui;
        void Shot(string name)
        {
            ui.WaitForIdle();
            if (args.Contains("--capture")) OutputPicture(ui,"library-"+name);
        }
        void Set(string name,string value)
        {
            var box = app.Panel("Inspector").Children.OfType<TextBox>().Single(b => b.AccessibleName == name);
            box.Text = value;
            ui.WaitForIdle();
        }
        void TaskComplete()
        {
            Check(desk.Pending.Wait(25000),"Studio timeout");
            ui.WaitForIdle();
        }
        app.Button("Example");
        desk.Select("test");
        ui.WaitForIdle();
        app.Choose("Inspector","提取为组合节点");
        Check(desk.Page == "工程引用" && desk.Project.Schema == 1,"author without mutation " + desk.Status);
        Set("包标识","lab.meter");
        Set("节点名称","电压检查");
        Set("input1 · V","被测电压");
        CheckBox Preference() => app.Panel("Inspector").Children.OfType<CheckBox>()
            .Single(b => b.AccessibleName=="优先使用配套视图");
        Check(!Preference().IsChecked && Preference().IsEnabled,"default template is opt-in");
        var view = app.Panel("Inspector").Children.OfType<ComboBox>().Single();
        view.SelectedIndex=0;
        Check(!Preference().IsEnabled,"a default requires a companion");
        view.SelectedIndex=1;
        Preference().IsChecked=true;
        app.Choose("Inspector","更新预览");
        Check(Preference().IsChecked,"keep default during preview");
        app.View("Inspector").ScrollToTop();
        Shot("author");
        var file = Path.Combine(root,"shared.atelib");
        desk.ExportLibrary = _ => file;
        app.Choose("Inspector","导出组件包");
        Check(File.Exists(file),"export draft " + desk.Status);
        var lib = ComponentLibrary.Read(file);
        Check(lib.Nodes[0].UseViewByDefault && lib.Nodes[0].Inputs[0].Title == "被测电压",
            "exported default and input");
        app.Choose("Inspector","引用并替换所选");
        Check(desk.Page == "测试序列" && desk.Project.Blocks[4].Component?.Package == "lab.meter","apply " + desk.Status);
        var tree = (TreeDataGrid<string>)app.View("Board").Content!;
        var tile = app.Panel("Tools").Children.OfType<Button>().Single(b => b.Text == "电压检查");
        app.View("Tools").BringIntoView(tile);
        ui.WaitForIdle();
        var box = tree.GetRealizedItem(tree.SelectedIndex)!.WindowBounds;
        var from = tile.WindowBounds;
        ui.Drag(from.X+45,from.Y+14,box.X+110,box.Bottom-4,steps:12);
        ui.WaitForIdle();
        var added = desk.Project.Blocks[5];
        Check(added.Component is { Inputs.Length:0 } && added.Id == desk.Selected && added.Parent == "amps","drop to sequence " + desk.Status);
        app.Page("数据流");
        app.Wire("meter",added.Id,false);
        Check(desk.Project.Blocks[5].Component!.Inputs is [{ Source:"meter", Key:"input1" }],"wire typed pin " + desk.Status);
        var diagram = (NodeGraph)app.View("Board").Content!;
        Check(diagram.Data!.Find(added.Id) != null,"component data graph");
        desk.Select(added.Id);
        Set("low1","4.80");
        app.Choose("Inspector","应用实例参数");
        Check(desk.Project.Resolve(desk.Project.Blocks[5]).Low == 4.8 && desk.Project.Resolve(desk.Project.Blocks[4]).Low == 4.95,
            "isolated instance parameters " + desk.Status);
        app.Choose("Inspector","插入配套视图");
        Check(desk.Project.Display is { Pages.Length:1 } layout && layout.Pages[0].Views.All(v =>
            v.Origin?.Package == "lab.meter" && v.Binding.Source.Instance == added.Id),"view bound to new instance " + desk.Status);
        app.Button("Run");
        TaskComplete();
        Check(desk.DesignCanvas!.View(desk.Project.Display!.Pages[0].Views[0].Id).Reading.Text.Contains("4.980"),"actual voltage " + desk.Status);
        app.Page("工程引用");
        var original = desk.Project.Digest();
        app.Choose("Inspector","移除引用");
        Check(desk.Status.Contains("实例") && desk.Status.Contains("页面") && desk.Project.Digest() == original,"remove impact");
        var upgrade = lib with { Version=2,Nodes=[lib.Nodes[0] with { Title="电压检查 2" }] };
        var newer = Path.Combine(root,"newer.atelib");
        upgrade.Save(newer);
        desk.ChooseLibraries = () => [newer];
        app.Choose("Tools","添加引用");
        Check(desk.Project.Digest() == original,"review cannot silently upgrade");
        Shot("review");
        app.Choose("Board","确认切换版本");
        Check(desk.Project.Libraries!.Single().Pin == upgrade.Pin(),"upgrade " + desk.Status);
        app.Button("Undo");
        Check(desk.Project.Digest() == original,"undo upgrade");
        File.Move(file,file+".moved");
        app.Button("Publish");
        TaskComplete();
        Check(desk.LastPackage != null && RunPackage.Open(desk.LastPackage).Visual!.Libraries!.Single().Pin == lib.Pin(),"offline publish " + desk.Status);
        app.Button("New");
        app.Page("工程引用");
        app.Choose("Tools","添加引用");
        ui.Window.RequestResize(1024,600);
        Shot("compact");
        var graph = app.Panel("Board").Children.OfType<NodeGraph>().Single();
        var camera = graph.CaptureViewState().RootCamera!.Value;
        Check(graph.Data!.Nodes.All(n => n.Position.X >= camera.Center.X - graph.Bounds.Width/2/camera.Zoom &&
            n.Position.X + 146 <= camera.Center.X + graph.Bounds.Width/2/camera.Zoom) &&
            graph.WindowBounds.Bottom <= app.View("Board").WindowBounds.Bottom,"fit internal flow on resize");
        Check(desk.Project.Libraries?.Length == 1 && desk.Project.Blocks.Length == 0,"new project can import a library");
        app.Choose("Inspector","添加到序列");
        Check(desk.Project.Blocks.Single().Title == "电压检查 2","public toolbox " + desk.Status);
        Console.WriteLine("Studio library authoring, export, drag, data-flow wiring, preview, dependency changes, undo and offline publication passed");
    }
}
