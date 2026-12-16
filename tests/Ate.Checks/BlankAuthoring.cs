using Ate;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class VisualChecks
{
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
        Check(File.Exists(desk.LastPackage), "manual release " + desk.Status);
    }
}
