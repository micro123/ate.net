using Ate;
using Ate.Controls;
using Ate.Devices;
using Ate.Extensions;
using Ate.Runner;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.TestEngine;

internal static partial class StationChecks
{
    internal static void DeviceSystem(string root, string[] args)
    {
        // Start with a hand-edited method and use the resulting files across separate Studio windows.
        var drivers = Path.Combine(root, "drivers");
        DriverDesktop(drivers, args);
        string extension = Path.Combine(drivers, "module.ateext");
        string draft = Path.Combine(drivers, "draft.atebench");
        var custom = DriverPackage.Read(extension).Driver;
        var store = DeviceExtensionStore.Local;
        var backend = args.Contains("--win32") ? BackendKind.Win32 : BackendKind.Offscreen;
        string studio = Path.Combine(root, "studio");
        string line = Path.Combine(root, "line.atestations");
        string package;
        VisualDesk desk = null!;
        using (var ui = TestSession.Start("Studio · 模拟设备系统", () =>
        {
            desk = new(studio, Application.Current!.Dispatcher)
            {
                ChooseDeviceExtension = () => extension, ChooseBenchFile = () => draft, ChooseStations = _ => line
            };
            return desk.Shell.Root;
        }, 1360, 900, backend, initialize: app => app.Theme = ConsoleBindings.StudioTheme()))
        {
            Panel Panel(string name) => (Panel)desk.Shell.Find<ScrollViewer>(name).Content!;
            void Toolbar(string name) => Click(ui, desk.Shell.Find<Button>(name));
            void Use(string panel, string text)
            {
                ui.WaitForIdle();
                if (panel == "Tabs") StudioNavigation.Reveal(ui, desk, text);
                var control = Panel(panel).Children.OfType<Button>().SingleOrDefault(b => b.Text == text || b.Name == text)
                    ?? throw new InvalidOperationException($"{panel} / {text} / {desk.Status}");
                desk.Shell.Find<ScrollViewer>(panel).BringIntoView(control);
                Click(ui, control);
            }
            void Page(string page) => Use("Tabs", page);
            void Tool(string name) => Use("Tools", name);
            void Apply(string name) => Use("Inspector", name);
            T Property<T>(string name) where T : Control =>
                Panel("Inspector").Children.OfType<T>().Single(c => c.Name == name);
            void AddRole(string title, string id, bool useInstalled = false)
            {
                Tool("添加 · " + title);
                Property<TextBox>("RoleId").Text = id;
                if (useInstalled)
                {
                    Panel("Board").Children.OfType<ComboBox>().Single().SelectedIndex = 1;
                    Property<ComboBox>("RoleTransport").SelectedIndex = 1;
                    Property<TextBox>("RoleBaud").Text = "57600";
                    Property<TextBox>("RoleTimeout").Text = "1750";
                    Preview(ui, args, "role");
                }
                Apply("添加角色");
                Check(desk.Project.DeviceRoles?.Any(r => r.Id == id) == true, "add role " + desk.Status);
            }
            void Add(string role, string method)
            {
                Tool("DeviceTool." + role + "." + method);
                var block = desk.Project.Blocks.SingleOrDefault(b => b.Id == desk.Selected);
                Check(block?.Action?.Method == method && block.Device == role, "insert " + method + " " + desk.Status);
            }
            Page("产品模板");
            Use("Board", "从设备调试配置新建…");
            Check(desk.Project.DeviceRoles?.Single().Driver == custom && desk.Project.Blocks[0].Value == .75 &&
                desk.Project.Blocks[^1] is { Kind:BlockKind.Report, Unit:"A" } &&
                desk.Project.DeviceRoles[0].Link.Transport == "uart", "v2 import " + desk.Status);
            Check(!Panel("Tools").Children.OfType<Button>().Any(b => b.Name?.StartsWith("DeviceTool.") == true),
                "inactive driver must not populate the toolbox");
            Page("设备扩展");
            Tool("安装驱动包…");
            Check(store.Read().Installed.Single().Grant == DeviceAudience.None, desk.Status);
            Reject(() => store.Read().Authorize(custom, DeviceAudience.Studio));
            Panel("Inspector").Children.OfType<ComboBox>().Single().SelectedIndex = 2;
            Apply("授权并启用此版本");
            Check(store.Read().Installed.Single().Grant == DeviceAudience.Both, desk.Status);
            Page("产品模板");
            Use("Board", "空白设备工程");
            Check(desk.Project.Blocks.Length == 0 && desk.Page == "设备角色", desk.Status);
            AddRole("直流电压源", "source");
            AddRole("电子负载", "load", true);
            AddRole("直流万用表", "meter");
            AddRole("温度采集", "probe");
            Check(desk.Project.DeviceRoles!.Single(r => r.Id == "load") is { Link.Baud:57600, Link.TimeoutMs:1750 } load &&
                load.Driver == custom, "new role uses approved version");
            Tool("返回测试序列");
            Check(Panel("Tools").Children.OfType<Button>().Count(b => b.Name?.StartsWith("DeviceTool.") == true) == 11,
                "dynamic toolbox");
            Add("source", "setVoltage");
            Add("source", "enableOutput");
            Add("load", "setCurrent");
            Panel("Inspector").Children.OfType<TextBox>().ElementAt(1).Text = "0.75";
            Apply("应用参数");
            Check(desk.Project.Blocks[2].Value == .75, desk.Status);
            Add("load", "enableInput");
            Add("meter", "measureVoltage");
            Tool("上下限判定");
            Check(desk.Project.Blocks[5].Input == desk.Project.Blocks[4].Id && desk.Project.Blocks[5].Unit == "V",
                "automatic result and unit binding");
            var limits = Panel("Inspector").Children.OfType<TextBox>().ToArray();
            limits[^2].Text = "4.96";
            limits[^1].Text = "4.98";
            Apply("应用参数");
            Check(desk.Project.Blocks[5] is { Low:4.96, High:4.98 }, desk.Status);
            Add("meter", "measureCurrent");
            Add("probe", "readTemperature");
            Add("load", "disableInput");
            Add("source", "disableOutput");
            Preview(ui, args, "toolbox");
            Apply("编辑设备角色…");
            Apply("移除角色");
            Check(desk.Status.Contains("引用"), desk.Status);
            Property<TextBox>("RoleId").Text = "supply";
            Apply("应用更改");
            Check(desk.Project.Blocks.Count(b => b.Device == "supply") == 3, "rename references " + desk.Status);
            Toolbar("Undo");
            Check(desk.Project.Blocks[0].Device == "source", "role undo");
            Toolbar("Redo");
            Check(desk.Project.Blocks[0].Device == "supply", "role redo");
            Tool("返回测试序列");
            Toolbar("Run");
            Until(ui, () => !desk.Busy, () => desk.Status);
            Check(desk.Status.Contains("合格"), "empty project workflow " + desk.Status);
            Toolbar("Save");
            Check(VisualProject.Read(Path.Combine(studio, "visual", "DeviceProject.atevis")).Digest() == desk.Project.Digest(),
                "hand-built project");
            Console.WriteLine("Driver from local workspace · unsigned draft requires separate approval · blank project · 4 roles · 11 toolbox actions · manual bounds · rename, undo and redo");
            Page("产品模板");
            Use("Board", "直流模块 · 四设备负载扫描");
            var original = ModuleExample.Create();
            Check(desk.Project.Digest() == original.Digest(), "module example");
            Page("设备角色");
            Tool("load  ·  电子负载");
            Panel("Board").Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            Apply("应用更改");
            Check(desk.Project.DeviceRoles!.Single(r => r.Id == "load").Driver == custom &&
                desk.Project.Blocks.SequenceEqual(original.Blocks) && desk.Project.Specs.SequenceEqual(original.Specs),
                "switch driver without changing flow or limits " + desk.Status);
            Tool("返回测试序列");
            Toolbar("Save");
            var project = Path.Combine(studio, "visual", "DcModule.atevis");
            Toolbar("New");
            desk.Choose = () => project;
            Toolbar("Open");
            Check(desk.Project.DeviceRoles!.Single(r => r.Id == "load").Driver == custom, "reopened pin");
            File.Delete(extension);
            File.Delete(draft);
            Toolbar("Step");
            Until(ui, () => desk.Paused || !desk.Busy, () => desk.Status);
            Check(desk.Paused, "step " + desk.Status);
            Toolbar("Step");
            Until(ui, () => desk.Paused || !desk.Busy, () => desk.Status);
            Check(desk.Paused, "step " + desk.Status);
            Preview(ui, args, "module");
            Toolbar("Pause");
            Until(ui, () => !desk.Busy, () => desk.Status);
            Check(desk.Status.Contains("合格"), "module debug " + desk.Status);
            Toolbar("Publish");
            Until(ui, () => !desk.Busy, () => desk.Status);
            package = desk.LastPackage ?? throw new InvalidOperationException(desk.Status);
            var frozen = RunPackage.Open(package);
            Check(frozen.Visual!.Digest() == desk.Project.Digest(), "frozen project");
            Page("设备角色");
            Tool("工位与仪器…");
            var settings = (StationEditor)desk.Shell.Find<Border>("StationSettings").Child!;
            settings.CountInput.Text = "2";
            Click(ui, settings.Generate);
            Click(ui, settings.Sequential);
            Click(ui, settings.Export);
            Check(File.Exists(line), settings.Feedback.Text);
            Click(ui, settings.ApplyKey);
            Check(desk.Station == "S01", desk.Status);
            Console.WriteLine("Rebound the same driver in the four-instrument scan · save and reopen · step and publish · two stations");
        }
        DeviceSystemRunner(root, args, backend, package, line, custom);
    }

    private static void DeviceSystemRunner(string root, string[] args, BackendKind backend, string package, string line,
        DeviceDriver custom)
    {
        var storage = Path.Combine(root, "runner");
        RunnerModel model = null!;
        RunnerWindow view = null!;
        using (var ui = TestSession.Start("Runner · 直流模块测试", () =>
        {
            model = new(Application.Current!.Dispatcher, storage);
            view = new(model);
            return view.Root;
        }, 1100, 720, backend, initialize: app => app.Theme = RunnerTheme.Value))
        using (var bindings = new RunnerBindings(ui.Window, view))
        {
            model.Load(package);
            model.ChooseStations = _ => line;
            void Button(string name) => Click(ui, view.Find<Button>(name + "Key"));
            Button("Settings");
            var settings = (StationEditor)view.Find<Border>("StationSettings").Child!;
            Click(ui, settings.Import);
            Click(ui, settings.ApplyKey);
            Check(model.Ids.SequenceEqual(["S01","S02"]), model.Status);
            Click(ui, bindings.Input("S01"));
            foreach (var id in model.ScanOrder)
            {
                bindings.Input(id).InsertText("SIM-" + id);
                ui.PressKey(Key.Enter);
                ui.WaitForIdle();
            }
            Button("Start");
            Until(ui, () => !model.AnyRunning, () => model.Status);
            Check(model.Finished && model.CanReport && model.Ids.All(id => model[id].State.StartsWith("合格")),
                "Runner verdict " + model.Status);
            Preview(ui, args, "system");
        }
        var history = new RunArchive(storage);
        var runs = history.SearchAsync("").GetAwaiter().GetResult();
        Check(runs.Rows.Length == 2 && runs.Unavailable == 0, "runner history");
        List<TestRunResult> parallel = [];
        foreach (var row in runs.Rows)
        {
            var saved = history.ReadAsync(row.Key).GetAwaiter().GetResult();
            Verify(saved);
            parallel.Add(saved.Run);
        }
        Check(parallel.Max(r => r.StartedAt) < parallel.Min(r => r.FinishedAt), "station runs must overlap");
        var other = DeviceRunner("Ate.Runner.Headless", package, DeviceStations("uart", ["P", "Q"], independent:true),
            Path.Combine(root, "headless")).GetAwaiter().GetResult();
        foreach (var saved in other) Verify(saved);
        ReviewSystemArchive(root, args, backend, storage, custom);
        void Verify(ArchivedRun saved)
        {
            Check(saved.ReportVerified && saved.IntegrityVerified && saved.Run.Simulation &&
                saved.Run.Verdict == TestVerdict.Pass && saved.Run.Operations!.Select(o => o.Role).Distinct().Count() == 4 &&
                saved.Snapshot!.DeviceRoles!.Single(r => r.Id == "load").Driver == custom &&
                saved.Run.Steps.Count(s => s.Outputs.GetValueOrDefault("driverDigest")?.Text == custom.Digest) >= 7,
                "four-role archive and driver provenance");
        }
        Console.WriteLine("Desktop and Headless Runner · one package, two different station profiles, four verified reports and approved load driver");
    }

    private static void ReviewSystemArchive(string root, string[] args, BackendKind backend, string storage, DeviceDriver custom)
    {
        VisualDesk desk = null!;
        using var ui = TestSession.Start("Studio · 运行历史", () =>
        {
            desk = new(Path.Combine(root, "review"), Application.Current!.Dispatcher) { RunnerStorage = storage };
            return desk.Shell.Root;
        }, 1280, 820, backend, initialize: app => app.Theme = ConsoleBindings.StudioTheme());
        desk.Page = "运行历史";
        desk.Refresh();
        Panel Panel(string name) => (Panel)desk.Shell.Find<ScrollViewer>(name).Content!;
        Panel("Tools").Children.OfType<ComboBox>().First().SelectedIndex = 1;
        Click(ui, Panel("Tools").Children.OfType<Button>().Single(b => b.Text == "全部工程"));
        Until(ui, () => desk.HistoryPending.IsCompleted && desk.Status.Contains("2 条记录"), () => desk.Status);
        var row = Panel("Board").Children.OfType<Button>().First(b => b.Content is Grid);
        Click(ui, row);
        Until(ui, () => desk.HistoryPending.IsCompleted && !desk.Status.Contains("正在读取"), () => desk.Status);
        var text = string.Join("\n", Panel("Inspector").Children.OfType<TextBlock>().Select(t => t.Text));
        Check(text.Contains(custom.Id + "@" + custom.Version) && text.Contains("报告校验通过") &&
            text.Contains("工位配置") && text.Contains("运行包"), "visible provenance " + text);
        Preview(ui, args, "system-history");
    }
}
