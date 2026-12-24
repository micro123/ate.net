using Ate;
using Ate.Simulation;
using Ate.Visual;
using Ate.Views;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class StationChecks
{
    internal static void InstrumentDesktop(string root, string[] args)
    {
        Directory.CreateDirectory(root);
        var drafted = Path.Combine(root, "matrix.atebench");
        var matrix = DriverDraft.New(StandardDomains.Matrix) with
            { Settings = Settings(StandardDomains.Matrix, ("route.row","3"), ("route.column","6")) };
        matrix.Save(drafted);
        var backend = args.Contains("--win32") ? BackendKind.Win32 : BackendKind.Offscreen;
        VisualDesk desk = null!;
        using var ui = TestSession.Start("Studio · 仪器与采样", () =>
        {
            desk = new(root, Application.Current!.Dispatcher) { ChooseBenchFile = () => drafted };
            return desk.Shell.Root;
        }, 1360, 900, backend, initialize: app => app.Theme = ConsoleBindings.StudioTheme());
        Panel Panel(string name) => (Panel)desk.Shell.Find<ScrollViewer>(name).Content!;
        void Use(string name, string title)
        {
            ui.WaitForIdle();
            if (name == "Tabs") StudioNavigation.Reveal(ui, desk, title);
            var target = Panel(name).Children.OfType<Button>().Single(b => b.Text == title || b.Name == title);
            desk.Shell.Find<ScrollViewer>(name).BringIntoView(target);
            Click(ui, target);
        }
        void Toolbar(string name) => Click(ui, desk.Shell.Find<Button>(name));
        T Field<T>(string name) where T : Control => Panel("Inspector").Children.OfType<T>().Single(c => c.Name == "DeviceField_" + name);
        Use("Tabs", "产品模板");
        Use("Board", "从设备调试配置新建…");
        Check(desk.Project.Schema == 4 && Field<TextBox>("route_row").Text == "3" && Field<TextBox>("route_column").Text == "6",
            "import nested settings " + desk.Status);
        Use("Tabs", "产品模板");
        Use("Board", "标准仪器 · 10 Ω 电阻与纹波");
        Check(desk.Project.DeviceRoles?.Length == 8 && desk.Project.Name == "InstrumentCircuit", desk.Status);
        desk.Select("route");
        Field<TextBox>("route_row").Text = "4";
        Field<TextBox>("route_column").Text = "8";
        Use("Inspector", "应用参数");
        Check(desk.Project.Blocks.Single(b => b.Id == "route").Settings!.Fields["route"].Fields["column"].Number == 8, desk.Status);
        Toolbar("Undo");
        desk.Select("close");
        Field<ComboBox>("closed").SelectedIndex = 0;
        Use("Inspector", "应用参数");
        Check(!desk.Project.Blocks.Single(b => b.Id == "close").Settings!.Fields["closed"].Boolean, desk.Status);
        Toolbar("Undo");
        desk.Select("wave");
        var count = Field<TextBox>("timebase_count");
        count.Text = "20.2";
        Check(!Panel("Inspector").Children.OfType<Button>().Single(b => b.Text == "应用参数").IsEnabled,
            "non-integral point count");
        count.Text = "240";
        Field<TextBox>("timebase_interval").Text = "250";
        Use("Inspector", "应用参数");
        Check(desk.Project.InstrumentSampling(desk.Project.Blocks.Single(b => b.Id == "wave"))!.Count == 240, desk.Status);
        Preview(ui, args, "instrument");
        Toolbar("Save");
        var path = Path.Combine(root, "visual", "InstrumentCircuit.atevis");
        var digest = desk.Project.Digest();
        Toolbar("New");
        desk.Choose = () => path;
        Toolbar("Open");
        Check(desk.Project.Digest() == digest, "reopened " + desk.Status);
        Toolbar("Step");
        Until(ui, () => desk.Paused || !desk.Busy, () => desk.Status);
        Check(desk.Paused, desk.Status);
        Toolbar("Pause");
        Until(ui, () => !desk.Busy, () => desk.Status);
        Check(desk.Status.Contains("合格"), desk.Status);
        Toolbar("Publish");
        Until(ui, () => !desk.Busy, () => desk.Status);
        Check(desk.LastPackage != null && RunPackage.Open(desk.LastPackage).Digest == digest, desk.Status);
        Use("Tabs", "产品模板");
        Use("Board", "模拟协议 · Modbus、CAN 与串行帧");
        Check(desk.Project.Name == "ProtocolCheck", desk.Status);
        desk.Select("tcp");
        Field<TextBox>("address").Text = "15";
        Check(!Panel("Inspector").Children.OfType<Button>().Single(b => b.Text == "应用参数").IsEnabled, "range interlock");
        Field<TextBox>("count").Text = "1";
        Use("Inspector", "应用参数");
        Check(desk.Project.Blocks.Single(b => b.Id == "tcp").Settings!.Fields["address"].Number == 15, desk.Status);
        Console.WriteLine("Studio · templates, nested fields, bool, unit and range checks, draft import, undo, edit, single step, save, reopen, publish");
    }
}
