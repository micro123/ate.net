using Ate;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class VisualChecks
{
    private static void AuthorProducts(TestSession ui, VisualDesk desk, string root, Action<Control> click,
        Action<string> page, Func<string, Button> tool)
    {
        void Command(string id) => click(desk.Shell.Find<Button>(id));
        void Insert(string text)
        {
            var button = tool(text);
            desk.Shell.Find<ScrollViewer>("Tools").BringIntoView(button);
            click(button);
        }

        foreach (var model in ProductModels.All)
        {
            Command("New");
            page("产品模板");
            var viewport = desk.Shell.Find<ScrollViewer>("Board");
            var template = ((Panel)viewport.Content!).Children.OfType<Button>().Single(b => b.Text == "空白工程 · " + model.Name);
            ui.WaitForIdle();
            viewport.BringIntoView(template);
            click(template);
            Check(desk.Project.Blocks.Length == 0 && desk.Project.Model == model.Id, "empty " + model.Name);
            Insert(model.Probes[0].Title);
            Check(desk.Project.Blocks.Length == 0 && desk.Status.Contains("扫描范围"), "require scan");
            Insert("添加扫描 · " + model.Unit);
            Check(desk.Project.Blocks.Single().Kind == BlockKind.Sweep, "insert scan " + desk.Status);
            int expected = 1;
            for (int channel = 0; channel < ProductModels.Channels(model).Length; ++channel)
            {
                if (channel > 0)
                {
                    var palette = (Panel)desk.Shell.Find<ScrollViewer>("Tools").Content!;
                    click(palette.Children.OfType<ComboBox>().Single());
                    ui.PressKey(Key.Down);
                    ui.PressKey(Key.Enter);
                    ui.WaitForIdle();
                }
                foreach (var probe in model.Probes)
                {
                    Insert(probe.Title);
                    if (expected == 1)
                    {
                        Command("Undo");
                        Check(desk.Project.Blocks.Length == 1, "undo measurement pair");
                        Insert(probe.Title);
                    }
                    expected += 2;
                    var nodes = desk.Project.Blocks;
                    Check(nodes.Length == expected && nodes[^2].Value == ProductModels.Channels(model)[channel] &&
                        nodes[^2].Input == nodes[0].Id && nodes[^1].Input == nodes[^2].Id &&
                        nodes[^1].Low == probe.Low && nodes[^1].High == probe.High, "add " + probe.Title + " " + desk.Status);
                }
            }
            Command("Save");
            var saved = desk.Project.Digest();
            Command("New");
            var file = model.Id + "-Custom.atevis";
            desk.Choose = () => Path.Combine(root, "visual", file);
            Command("Open");
            Check(desk.Project.Digest() == saved && desk.Project.Blocks.Length == expected, "reopen " + model.Name);
            Command("Publish");
            WaitForPlan(desk, ui);
            Check(File.Exists(desk.LastPackage), "publish " + model.Name + " " + desk.Status);
        }
    }

    private static void AuthorSweep(TestSession ui, VisualDesk desk, Action<Control> click,
        Action<TextBox,string> type, Action<string> page, Func<string,Button> tool)
    {
        void Command(string id) => click(desk.Shell.Find<Button>(id));
        Panel Props() => (Panel)desk.Shell.Find<ScrollViewer>("Inspector").Content!;
        void Field(string label, string value)
        {
            var children = Props().Children.ToList();
            int i = children.FindIndex(c => c is TextBlock text && text.Text == label);
            Check(i >= 0 && children[i+1] is TextBox, "missing field " + label);
            type((TextBox)children[i+1], value);
        }
        void Choose(string text)
        {
            var box = Props().Children.OfType<ComboBox>().Single(c => c.Items!.Cast<string>().Any(x => x.StartsWith(text)));
            int index = Array.FindIndex(box.Items!.Cast<string>().ToArray(), x => x.StartsWith(text));
            click(box);
            for (int i = 0; i < index; ++i) ui.PressKey(Key.Down);
            ui.PressKey(Key.Enter);
            ui.WaitForIdle();
            Check(box.SelectedIndex == index, "choose " + text);
        }
        void Insert(string label)
        {
            var tools = (Panel)desk.Shell.Find<ScrollViewer>("Tools").Content!;
            var search = tools.Children.OfType<Grid>().Single().Children.OfType<TextBox>().Single();
            type(search, label);
            var button = tool(label);
            Check(button.Visible, label);
            int before = desk.Project.Blocks.Length;
            click(button);
            Check(desk.Project.Blocks.Length == before + 1, label + " " + desk.Status);
        }
        Command("New");
        type(desk.Shell.Find<TextBox>("ProjectName"), "HandBuilt");
        page("仪器");
        click(tool("模拟电压表"));
        page("测试序列");
        Insert("设置电源");
        Field("电源电压 (V)", "5.010");
        Insert("遍历数值");
        Field("显示名称", "负载扫描");
        Field("遍历值（逗号分隔）", "0, 0.5, 1");
        Insert("设置负载");
        Choose("负载扫描");
        Insert("测量电压");
        Choose("电压表1");
        Insert("上下限判定");
        Choose("测量电压");
        Field("显示名称", "输出电压");
        Field("下限", "4.950");
        Field("上限", "5.050");
        Insert("如果超限");
        Choose("输出电压");
        Insert("偏差复核");
        Choose("测量电压");
        Insert("跳出循环");
        Command("Check");
        Check(desk.Status.Contains("接线"), "missing wire diagnostic " + desk.Status);
    }

    private static void ReopenSweep(TestSession ui, VisualDesk desk, string root, Action<Control> click)
    {
        void Command(string id) => click(desk.Shell.Find<Button>(id));
        Command("Save");
        string path = Path.Combine(root, "visual", "HandBuilt.atevis");
        Check(File.Exists(path), "manual save " + desk.Status);
        Command("New");
        desk.Choose = () => path;
        Command("Open");
        Check(desk.Project.Blocks.Length == 8 && desk.Project.Blocks.All(b => b.Kind != BlockKind.Script), "manual reopen");
        for (int i = 0; i < 3 && desk.Station != "D"; i++) Command("Target");
        Command("Run");
        Check(desk.Pending.Wait(15000), "author simulation");
        ui.WaitForIdle();
        var lines = desk.Log.Lines;
        Check(lines[^1].Level == "失败" && lines.Any(x => x.Message.Contains("4.92")) &&
            lines.Any(x => x.Message.Contains("-1.6")) && lines.Count(x => x.Message.StartsWith("负载扫描")) == 2,
            "manual branch " + desk.Status);
        Command("Publish");
        WaitForPlan(desk, ui);
        Check(File.Exists(desk.LastPackage), "manual release " + desk.Status);
    }
}
