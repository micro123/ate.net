using Ate;
using Ate.Controls;
using Ate.Views;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Core;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.Gui.Platform;
using SimpleSharp.Gui.Rendering;
using SimpleSharp.TestEngine;

if (args is ["--studio-simulation"]) return Ate.Collaboration.SimulationWorker.Serve().GetAwaiter().GetResult();
if (args is ["--script-worker"]) return Ate.Scripts.ScriptWorker.Serve();
if (args is ["--managed-worker"]) return Ate.Scripts.ManagedWorker.Serve().GetAwaiter().GetResult();
if (args is ["--create-managed" or "--check-managed" or "--publish-managed", ..])
    return Ate.Scripts.ManagedCommands.Run(args);
if (args is ["--domains"]) return Ate.Components.DomainCatalog.ListCommand();
Ate.Simulation.SimulationRuntime.Install();
if (args is ["--export-program-library",var programFile,var libraryName,var libraryVersion,var libraryFile])
{
    try
    {
        var source=Ate.Visual.VisualProject.Read(programFile);
        var library=Ate.Components.ProgramBlueprint.Export(source,libraryName,int.Parse(libraryVersion));
        library.Save(libraryFile);
        Console.WriteLine(library.Pin());
        return 0;
    }
    catch(Exception e) { Console.Error.WriteLine(e.Message); return 2; }
}
if (args is ["--create-domain-project",var domainFile,var projectName,var outputProject,..var dependencies])
{
    try
    {
        var project=Ate.Components.ProgramBlueprint.Create(projectName,Ate.Components.ComponentLibrary.Read(domainFile),
            dependencies.Select(Ate.Components.ComponentLibrary.Read).ToArray());
        project.Save(outputProject,overwrite:false);
        return 0;
    }
    catch(Exception e) { Console.Error.WriteLine(e.Message); return 2; }
}
if(args is ["--create-domain-project" or "--export-program-library",..]) return 2;
if (args is ["--device-sdk", ..]) return DeviceSdkCommand.Run(args[1..]);
if (args is ["--device-extensions", ..]) return Ate.Extensions.DeviceCommands.Run(args[1..]);

if (args is ["--pack-plugin", var folder, var destination])
{
    try { Ate.Scripts.PluginCatalog.Pack(folder, destination); return 0; }
    catch (Exception e) { Console.Error.WriteLine(e.Message); return 2; }
}
if (args.Contains("--pack-plugin")) return 2;

if (args is ["--create-output-example" or "--create-program-example" or "--create-sensors-example" or "--create-device-example" or "--create-instrument-example" or "--create-signal-example" or "--create-protocol-example" or "--create-panel-example", var example])
{
    try
    {
        if (!example.EndsWith(".atevis", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("模拟设备示例需要 .atevis 工程文件名。");
        var project = args[0] switch
        {
            "--create-program-example" => Ate.Visual.ProgramExamples.DcModule(),
            "--create-sensors-example" => Ate.Simulation.ModuleExample.Sensors(),
            "--create-output-example" => Ate.Simulation.ModuleExample.OutputBlocks(),
            "--create-signal-example" => Ate.Simulation.SignalExample.Create(),
            "--create-instrument-example" => Ate.Simulation.InstrumentExamples.Circuit(),
            "--create-protocol-example" => Ate.Simulation.InstrumentExamples.Frames(),
            "--create-panel-example" => Ate.Simulation.ModuleExample.Panel(),
            _ => Ate.Simulation.ModuleExample.Create()
        };
        Ate.Visual.VisualRun.Check(project);
        project.Save(example, overwrite:false);
        Console.WriteLine(Path.GetFullPath(example));
        return 0;
    }
    catch (Exception e) { Console.Error.WriteLine(e.Message); return 2; }
}
if (args.Any(a => a is "--create-output-example" or "--create-program-example" or "--create-sensors-example" or "--create-device-example" or "--create-instrument-example" or "--create-signal-example" or "--create-protocol-example" or "--create-panel-example")) return 2;

if (args is ["--publish-visual", var sourceFile, var packages])
{
    try
    {
        var project = Ate.Visual.VisualProject.Read(sourceFile);
        Console.WriteLine(RunPackage.Publish(Path.GetFullPath(packages),project));
        return 0;
    }
    catch (Exception e) { Console.Error.WriteLine(e.Message); return 2; }
}
if (args.Contains("--publish-visual")) return 2;

if (args is ["--inspect-panel", var operation])
{
    try
    {
        if (!Enum.TryParse<Ate.Visual.PanelOperation>(operation, ignoreCase:true, out var action) ||
            !Enum.GetNames<Ate.Visual.PanelOperation>().Contains(operation, StringComparer.OrdinalIgnoreCase) ||
            action == Ate.Visual.PanelOperation.Launch)
            throw new ArgumentException("请指定 Wait、Enter、Click、Read、Assert 或 Screenshot。");
        var controls = Ate.Components.GuiAutomationHost.Current.PreviewAsync(action, false, () => { }, default)
            .GetAwaiter().GetResult();
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(controls));
        return 0;
    }
    catch (Exception e) { Console.Error.WriteLine(e.Message); return 2; }
}
if (args.Contains("--inspect-panel")) return 2;

var storage = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ate.Net", "Simulation");
if (args.Length >= 2 && args[0] == "--data-root" && !string.IsNullOrWhiteSpace(args[1]))
{
    storage = Path.GetFullPath(args[1]);
    args = args[2..];
}
string? runnerData = null;
if (args.Length >= 2 && args[0] == "--runner-data" && !string.IsNullOrWhiteSpace(args[1]))
{
    runnerData = Path.GetFullPath(args[1]);
    args = args[2..];
}
if (args.Contains("--data-root") || args.Contains("--runner-data")) return 2;

if (args is ["--zus-scope", _, ..]) return ScopeCommands.RunAsync(args[1..]).GetAwaiter().GetResult();
if (args is [var guiProject] && guiProject.EndsWith(".ategui", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine("请为当前 Studio 安装 GUI 自动化编辑器。");
    return 2;
}

TestPlanDefinition? testPlan = null;
MusicGuiPlayer? musicPlayer = null;
if (args is ["--music-gui-demo", var planFile, var playerAssembly, var checksAssembly])
{
    try
    {
        var planBytes = RunPackage.ReadSnapshot(planFile, 1024 * 1024, default);
        testPlan = TestPlanJson.Open(planBytes);
        musicPlayer = new(playerAssembly, checksAssembly, Environment.CurrentDirectory);
    }
    catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException or TestPlanException)
    { Console.Error.WriteLine("无法打开 music.net 演示测试。 " + error.Message); return 2; }
}
else if (args.Contains("--music-gui-demo"))
{
    Console.Error.WriteLine("用法：--music-gui-demo <测试计划> <Music.Desktop.dll> <Ate.Checks.dll>");
    return 2;
}

if (args is [var testPlanFile] && testPlanFile.EndsWith(".testplan.json", StringComparison.OrdinalIgnoreCase))
{
    try { testPlan = TestPlanJson.Open(RunPackage.ReadSnapshot(testPlanFile, 1024 * 1024, default)); }
    catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or TestPlanException)
    { Console.Error.WriteLine("无法打开测试计划。 " + error.Message); return 2; }
}

return DesktopThread.Run(() =>
{
    using var app = new Application(BackendKind.Auto) { Theme = ConsoleTheme.Value };
    bool legacy = args.Contains("--console") || args.Contains("--operator") || args.Any(a => a.StartsWith("--project="));
    if (!legacy) app.Theme = ConsoleBindings.StudioTheme();
    using var platform = PlatformContext.Attach(app, new() { Identity = new("net.ate.studio") });
    bool fullscreen = args.Contains("--fullscreen");
    var size = ConsoleBindings.LaunchSize(app);
    var title = args is ["--device-bench"] ? "ATE.NET Studio  |  设备与通信"
        : args is ["--zus-scope"] ? "ATE.NET Studio  |  示波器采集"
        : args is ["--driver-workspace"] ? "ATE.NET Studio  |  驱动开发"
        : testPlan != null ? "ATE.NET Studio  |  " + (testPlan.Title ?? testPlan.Id)
        : legacy ? "ATE.NET  |  四工位操作台" : "ATE.NET Studio  |  测试工程开发";
    using var window = new GuiWindow(app, title, size.Width, size.Height,
        fullscreen ? WindowTarget.Fullscreen : WindowTarget.Window, (uint)WindowStyle.Resizable);
    var logo = DesktopIcons.Bitmap("studio");
    var desktop = platform.ForWindow(window);
    desktop.SetIcons(new(new PlatformImage(logo.Width, logo.Height, logo.Pixels.Span)));
    if (!fullscreen) desktop.SetSizeConstraints(new(DesktopLayout.MinimumSize));
    if (args is ["--zus-scope"])
    {
        string? Choose(ScopeFile operation)
        {
            if (operation == ScopeFile.Open)
                return platform.Files.OpenFile(window, new() { Title = "打开波形记录", Filters = [new("ZUS 波形", "*.wfm")] }).Paths.FirstOrDefault();
            string extension = operation == ScopeFile.Csv ? "csv" : "wfm";
            string label = operation == ScopeFile.Csv ? "CSV 数据" : "ZUS 波形";
            return platform.Files.SaveFile(window, new() { Title = "另存" + label,
                DefaultName = "waveform." + extension, DefaultExtension = extension,
                Filters = [new(label, "*." + extension)] }).Paths.FirstOrDefault();
        }
        var workspace = new ScopeWorkspace(app.Dispatcher, Choose);
        window.Closing += (_, e) =>
        {
            if (!workspace.Busy) return;
            e.Cancel = true;
            workspace.CloseWhenIdle(window.RequestClose);
        };
        window.Mount(StudioUi.ToolWindow("scope", "示波器采集  ·  ZUS", workspace, "仅读取"));
        app.Run(window);
        return 0;
    }
    if (args is ["--driver-workspace"])
    {
        string? Choose(DriverFile kind, string name)
        {
            if (kind == DriverFile.Open)
                return platform.Files.OpenFile(window, new() { Title = "打开驱动草稿", Filters = [new("驱动草稿", "*.atebench")] }).Paths.FirstOrDefault();
            if (kind == DriverFile.ImportType)
                return platform.Files.OpenFile(window, new() { Title = "导入设备类型", Filters = [new("设备类型", "*.atedevice")] }).Paths.FirstOrDefault();
            if (kind == DriverFile.ExportType)
                return platform.Files.SaveFile(window, new() { Title = "另存设备类型", DefaultName = name + ".atedevice",
                    DefaultExtension = "atedevice", Filters = [new("设备类型", "*.atedevice")] }).Paths.FirstOrDefault();
            var extension = kind == DriverFile.Pack ? "ateext" : "atebench";
            var label = kind == DriverFile.Pack ? "驱动扩展包" : "驱动草稿";
            return platform.Files.SaveFile(window, new() { Title = "另存" + label, DefaultName = name + "." + extension,
                DefaultExtension = extension, Filters = [new(label, "*." + extension)] }).Paths.FirstOrDefault();
        }
        var drivers = new DriverWorkspace(Path.Combine(storage, "DriverWorkspace"), app.Dispatcher, Choose);
        window.Closing += (_, e) => { if (drivers.Busy) e.Cancel = true; };
        window.Closed += (_,_) => drivers.StopSharing();
        window.Mount(drivers.Shell);
        app.Run(window);
        return 0;
    }
    if (args is ["--device-bench"])
    {
        string? Choose(bool save) => save
            ? platform.Files.SaveFile(window, new() { Title = "另存设备配置", DefaultName = "source.atebench",
                DefaultExtension = "atebench", Filters = [new("设备配置", "*.atebench")] }).Paths.FirstOrDefault()
            : platform.Files.OpenFile(window, new() { Title = "打开设备配置", Filters = [new("设备配置", "*.atebench")] }).Paths.FirstOrDefault();
        var bench = new DeviceWorkspace(Path.Combine(storage, "DeviceBench"), app.Dispatcher, Choose);
        window.Closing += (_, e) => { if (bench.Busy) e.Cancel = true; };
        window.Mount(bench.Shell);
        app.Run(window);
        return 0;
    }
    if (testPlan != null)
    {
        string? ChoosePlan()
        {
            var file = platform.Files.SaveFile(window, new()
            {
                Title = "另存测试计划", DefaultName = "music-search-copy.testplan.json",
                DefaultExtension = "json", Filters = [new("测试计划", "*.testplan.json")]
            });
            return file.Succeeded ? file.Paths.Single() : null;
        }
        var musicGuiDemo = musicPlayer == null ? null : new MusicGuiDemo(testPlan, musicPlayer, app.Dispatcher, ChoosePlan);
        musicGuiDemo?.AttachWindow(window);
        window.Mount(TestPlanPreview.Create(testPlan, musicGuiDemo));
        app.Run(window);
        return 0;
    }
    if (!legacy && !args.Contains("--lab") && !args.Contains("--scripts") && !args.Contains("--managed"))
    {
        var desk = new VisualDesk(storage, app.Dispatcher);
        desk.ChooseWorkflowTemplate = () => platform.Files.OpenFile(window,new() { Title="打开工作流模板",
            Filters=[new("工作流模板","*.json")] }).Paths.FirstOrDefault();
        desk.ChooseWorkflowExport = (template,name) => template
            ? PickVisualFile("导出工作流模板",name+".json","json","工作流模板")
            : PickVisualFile("导出独立工程与条款索引",name+".zip","zip","工作流工程集");
        desk.ChooseWaveCsv = () => platform.Files.OpenFile(window, new() { Title = "导入单周期任意波",
            Filters = [new("归一化采样值", "*.csv")] }).Paths.FirstOrDefault();
        desk.ChooseDeviceExtension = () => platform.Files.OpenFile(window, new() { Title = "安装本机设备驱动",
            Filters = [new("设备驱动扩展", "*.ateext")] }).Paths.FirstOrDefault();
        desk.ChooseBenchFile = () => platform.Files.OpenFile(window, new() { Title = "从调试配置新建设备工程",
            Filters = [new("设备调试配置", "*.atebench")] }).Paths.FirstOrDefault();
        if (runnerData != null) desk.RunnerStorage = runnerData;
        desk.Choose = () => platform.Files.OpenFile(window, new() { Title = "打开可视化工程", Filters = [new("可视化工程", "*.atevis")] }).Paths.FirstOrDefault();
        desk.ChooseData = () => platform.Files.OpenFile(window, new() { Title = "打开测试数据", AllowMultiple = true,
            Filters = [new("测试数据和独立报告", "*.atedata;*.json;*.csv")] }).Paths.ToArray();
        desk.SaveData = (name, ext) => PickVisualFile("另存为", name, ext, "测试数据");
        desk.ChooseProjects = () => platform.Files.OpenFile(window, new() { Title = "添加到工程树", AllowMultiple = true, Filters = [new("可视化工程", "*.atevis")] }).Paths.ToArray();
        desk.ChooseLibraries = () => platform.Files.OpenFile(window,new() { Title="选择组件包及依赖",AllowMultiple=true,
            Filters=[new("组件包","*.atelib")] }).Paths.ToArray();
        desk.ExportLibrary = name => PickVisualFile("导出组件包",name,"atelib","组件包");
        desk.ChooseComposite = () => platform.Files.OpenFile(window,new() {Title="导入组合型号",
            Filters=[new("组合型号","*.atemodel")]}).Paths.FirstOrDefault();
        desk.ExportComposite = (name,script) => script ? PickVisualFile("导出仿真驱动模板",name,"js","JavaScript")
            : PickVisualFile("导出组合型号",name,"atemodel","组合型号");
        desk.ChooseSavePath = name => PickVisualFile("另存为新工程", name, "atevis", "可视化工程");
        desk.ChooseRemotePackage = () => platform.Files.OpenFile(window, new()
        {
            Title = "选择要下载的运行包", Filters = [new("ATE.NET 运行包", "*.atepkg")]
        }).Paths.FirstOrDefault();
        desk.ChooseStations = save => save ? PickVisualFile("导出工位配置", "bench", "atestations", "工位配置")
            : platform.Files.OpenFile(window, new() { Title = "打开工位配置", Filters = [new("工位配置", "*.atestations")] }).Paths.FirstOrDefault();
        desk.ChooseSpecFile = save => save ? PickVisualFile("导出规格", "规格.xlsx", "xlsx", "Excel 工作簿")
            : platform.Files.OpenFile(window, new() { Title = "导入规格", Filters = [new("Excel 工作簿", "*.xlsx")] }).Paths.FirstOrDefault();
        desk.ChoosePreviewPath = () => PickVisualFile("导出打印版", "测试报告.html", "html", "HTML 报告");
        desk.ChooseCanLog = () => platform.Files.OpenFile(window, new() { Title = "打开 candump 日志",
            Filters = [new("CAN 日志", "*.log;*.txt")] }).Paths.FirstOrDefault();
        desk.ChoosePointFile = name => name == null
            ? platform.Files.OpenFile(window, new() { Title = "导入点表", Filters = [new("点表", "*.json")] }).Paths.FirstOrDefault()
            : PickVisualFile("导出点表", name, "json", "点表");
        desk.ChooseRecordings = () => platform.Files.OpenFile(window, new() { Title = "按工况编号导入归一化 CSV",
            AllowMultiple = true, Filters = [new("采集记录", "*.csv")] }).Paths.ToArray();
        desk.ChooseCsvTemplates = () => PickVisualFile("导出工况清单与 CSV 表头", "PCS-CSV.zip", "zip", "工况模板");
        desk.ChooseRecording = name => name == null
            ? platform.Files.OpenFile(window, new() { Title = "打开同步记录", Filters = [new("采集记录", "*.csv")] }).Paths.FirstOrDefault()
            : PickVisualFile("导出同步记录", name, "csv", "采集记录");
        desk.ChooseEvidence = name => name == null
            ? platform.Files.OpenFile(window, new() { Title = "选择检查附件", Filters =
                [new("检查材料", "*.png;*.jpg;*.jpeg;*.pdf;*.csv;*.txt;*.xlsx")] }).Paths.FirstOrDefault()
            : PickVisualFile("保存附件副本", name, Path.GetExtension(name).TrimStart('.'), "检查材料");
        desk.Log.ChooseExportPath = () => PickVisualFile("导出筛选日志", $"log-{DateTime.Now:yyyyMMdd-HHmmss}", "txt", "文本文件");
        string? PickVisualFile(string title, string name, string extension, string label)
        {
            var file = platform.Files.SaveFile(window, new()
            {
                Title = title, DefaultName = name, DefaultExtension = extension,
                Filters = [new(label, "*." + extension)]
            });
            if (file.Outcome == FileDialogOutcome.Cancelled) return null;
            if (!file.Succeeded) throw new IOException("选择保存位置失败，" + file.Outcome);
            return file.Paths.Single();
        }
        desk.Scripts = () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Ate.Studio.exe" : "Ate.Studio")) { ArgumentList = { "--data-root", storage, "--scripts" } });
        desk.Shell.Find<MenuItem>("ManagedMenu").Click += (_, _) =>
        {
            var launch = new System.Diagnostics.ProcessStartInfo(Ate.Scripts.ScriptWorker.Executable())
                { ArgumentList = { "--data-root", storage } };
            if (runnerData != null) { launch.ArgumentList.Add("--runner-data"); launch.ArgumentList.Add(runnerData); }
            launch.ArgumentList.Add("--managed");
            System.Diagnostics.Process.Start(launch)?.Dispose();
        };
        desk.Shell.Find<MenuItem>("DeviceBenchMenu").Click += (_, _) =>
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Ate.Scripts.ScriptWorker.Executable())
                { ArgumentList = { "--data-root", storage, "--device-bench" } })?.Dispose();
        desk.Shell.Find<MenuItem>("ScopeMenu").Click += (_, _) =>
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Ate.Scripts.ScriptWorker.Executable())
                { ArgumentList = { "--data-root", storage, "--zus-scope" } })?.Dispose();
        desk.Shell.Find<MenuItem>("DriverWorkspaceMenu").Click += (_, _) =>
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Ate.Scripts.ScriptWorker.Executable())
                { ArgumentList = { "--data-root", storage, "--driver-workspace" } })?.Dispose();
        window.Mount(desk.Shell);
        desk.AttachWindow(window);
        string[] files = args.Where(arg => arg != "--fullscreen").ToArray();
        if (files is [var project] && project.EndsWith(".atevis", StringComparison.OrdinalIgnoreCase))
            desk.OpenInitialProject(project);
        else if (files is ["--instruments", var source, var serial, var host, ..] && files.Length <= 5)
            desk.ConnectLocal(source,serial,host,files.Length == 5 ? files[4] : "5025");
        app.Dispatcher.TryPost(() => _ = desk.RestoreWorkspace());
        try { app.Run(window); }
        finally { desk.ShutdownTarget(); }
        return 0;
    }
    var model = new ConsoleViewModel(storage, app.Dispatcher, engineer: !args.Contains("--operator"));
    model.CloseRequested += window.RequestClose;
    if (runnerData != null) model.RunnerStorage = runnerData;
    if (!legacy)
    {
        var shell = new StudioShell(model);
        window.Mount(shell);
        using var docking = new StudioDock(shell, window);
        string? PickSource(string title, string label, string patterns)
        {
            var result = platform.Files.OpenFile(window, new()
            {
                Title = title, Filters = [new(label, patterns)]
            });
            if (result.Outcome == FileDialogOutcome.Cancelled) return null;
            if (!result.Succeeded) throw new IOException("导入文件选择失败，" + result.Outcome);
            return result.Paths.Single();
        }
        model.ChooseImportPath = () => PickSource("导入公共模块或资源到草稿", "模块和资源",
            model.ManagedProject ? "*.cs" : "*.js;*.json;*.csv;*.txt");
        model.ChoosePluginPath = () => PickSource("检查仿真插件", "ATE.NET 插件", "*.ateplugin");
        string? SaveAs(string name, string extension, string label)
        {
            var result = platform.Files.SaveFile(window, new()
            {
                Title = "导出到新文件", DefaultName = name, DefaultExtension = extension,
                Filters = [new(label, "*." + extension)]
            });
            if (result.Outcome == FileDialogOutcome.Cancelled) return null;
            if (!result.Succeeded) throw new IOException("选择导出位置失败，" + result.Outcome);
            return result.Paths.Single();
        }
        model.ChoosePackagePath = name => SaveAs(name, "atepkg", "ATE.NET 运行包");
        model.ChooseReportPath = name => SaveAs(name, "html", "仿真报告");
        model.ChooseTemplatePath = save =>
        {
            if (save) return SaveAs("simulation.atereport", "atereport", "ATE.NET 报告模板");
            var result = platform.Files.OpenFile(window, new()
            {
                Title = "载入报告模板", Filters = [new("ATE.NET 报告模板", "*.atereport")]
            });
            if (result.Outcome == FileDialogOutcome.Cancelled) return null;
            if (!result.Succeeded) throw new IOException("选择报告模板失败，" + result.Outcome);
            return result.Paths.Single();
        };
        model.OpenStudio(laboratory: args.Contains("--lab"), managed: args.Contains("--managed"));
        docking.Restore();
        try { app.Run(window); }
        finally { model.RememberWorkspace(); model.ShutdownAsync().GetAwaiter().GetResult(); }
        return 0;
    }
    var console = new OperatorConsole(model);
    window.Mount(console);
    using var bindings = ConsoleBindings.Attach(window, console);
    if (args.FirstOrDefault(a => a.StartsWith("--project=", StringComparison.Ordinal)) is { } selected)
    {
        try { model.UsePublishedProject(selected[10..]); }
        catch (Exception error) { Console.Error.WriteLine(error.Message); return 2; }
    }
    if (args.Contains("--lab")) model.OpenStudio(laboratory: true);
    else if (args.Contains("--studio")) model.OpenStudio();
    try { app.Run(window); }
    finally
    {
        model.ShutdownAsync().GetAwaiter().GetResult();
    }
    return 0;
});

public static class ConsoleBindings
{
    public static (int Width, int Height) LaunchSize(Application app) => DesktopLayout.LaunchSize(app);

    public static Theme StudioTheme(bool teal = false)
    {
        var theme = new ThemeBuilder(ConsoleTheme.Value);
        theme.Define(Theme.Keys.FontSize, _ => 14f);
        theme.Define(Theme.Keys.PopupBackground, _ => Color.White);
        theme.Define(Theme.Keys.WindowBackground, _ => teal ? Color.FromRgb(0xEAF3F0) : StudioUi.Canvas);
        theme.Define(Theme.Keys.Border, _ => Color.FromRgb(0xB0C2D1));
        theme.Define(Theme.Keys.MutedForeground, _ => StudioUi.Muted);
        if (teal)
        {
            theme.Define(Theme.Keys.Accent, _ => Color.FromRgb(0x006859));
            theme.Define(Theme.Keys.AccentHover, _ => Color.FromRgb(0x005B4E));
            theme.Define(Theme.Keys.AccentPressed, _ => Color.FromRgb(0x004B40));
            theme.Define(Theme.Keys.FocusRing, _ => Color.FromRgb(0x087B62));
            theme.Define(Theme.Keys.SelectionBackground, _ => Color.FromRgb(0xB5E9D7));
        }
        return theme.Build();
    }

    public static void AttachSource(GuiWindow window, ConsoleViewModel model, TextBox source)
    {
        model.LocateSource += line => SelectSourceLine(window, source, line);
    }

    public static void SelectSourceLine(GuiWindow window, TextBox source, int line)
    {
        window.Application.Dispatcher.TryPost(() =>
        {
            if (line < 1) return;
            string text = source.Text;
            int start = 0;
            for (int i = 1; i < line; i++)
            {
                int pos = text.IndexOf('\n', start);
                if (pos < 0) return;
                start = pos + 1;
            }
            int end = text.IndexOf('\n', start);
            source.Select(start, (end < 0 ? text.Length : end) - start);
        });
    }

    public static IDisposable Attach(GuiWindow window, OperatorConsole console)
    {
        console.Find<Border>("Logo").Child = DesktopIcons.Create("studio", 30);
        DesktopIcons.Command(console, "HistoryKey", "history");
        DesktopIcons.Command(console, "EngineeringKey", "files");
        DesktopIcons.Command(console, "LineKey", "loop");
        DesktopIcons.Command(console, "ModeKey", "station", size: 22);
        DesktopIcons.Command(console, "ReviewKey", "report", size: 22);
        DesktopIcons.Command(console, "StopKey", "stop", size: 22);
        DesktopIcons.Command(console, "StartKey", "play", size: 22);
        var scope = console.Find<WaveformView>("Scope");
        console.ViewModel.FitRequested += () => window.Application.Dispatcher.TryPost(() =>
        {
            if (!console.ViewModel.HasTrace) return;
            var chart = console.ViewModel.DetailsOpen ? scope : console.Find<WaveformView>("Preview");
            if (!console.ViewModel.DetailsOpen && !console.ViewModel.Wide) return;
            chart.Fit();
            var range = chart.GetChannelRange("voltage");
            double pad = range.Span * .1;
            chart.SetChannelRange("voltage", new(range.Minimum - pad, range.Maximum + pad));
        });
        console.ViewModel.ArchiveChanged += () =>
        {
            window.VirtualKeyboard.Hide();
            window.Application.Dispatcher.TryPost(() =>
            {
                if (console.ViewModel.HistoryOpen && console.ViewModel.ArchiveTrace)
                    console.Find<ComponentHost>("Archive").MountedComponent?.Find<WaveformView>("HistoryScope").Fit();
            });
        };
        console.ViewModel.HideKeyboard += () => window.VirtualKeyboard.Hide();
        var scripts = console.Find<ComponentHost>("StudioView").MountedComponent!;
        var source = scripts.Find<TextBox>("Source");
        var files = scripts.Find<TreeView<int>>("Files");
        foreach (var root in console.ViewModel.Entries) files.SetExpanded(root.Id, true);
        files.SelectionChanged += (_,_) =>
        {
            if (files.SelectedKey >= 1 && files.SelectedKey <= console.ViewModel.FileCount &&
                !console.ViewModel.Busy && console.ViewModel.StudioOpen)
                console.ViewModel.SelectDocument(files.SelectedKey - 1);
        };
        AttachSource(window, console.ViewModel, source);
        var scanner = console.Find<ComponentHost>("Continuous").MountedComponent!.Find<TextBox>("Scanner");
        scanner.KeyDown += (_, key) =>
        {
            if (key.IsDown && !key.Handled && key.Key == (int)Key.Enter && console.ViewModel.LineOpen)
            {
                console.ViewModel.Assign();
                key.Handled = true;
            }
        };
        var input = console.Find<TextBox>("SerialInput");
        var options = new VirtualKeyboardOptions(Presentation: VirtualKeyboardPresentation.Overlay)
            { AllowWithHardwareKeyboard = true };
        window.VirtualKeyboard.ConfigureOnEdit(window, VirtualKeyboardActivation.OnEdit, options: options);
        console.ViewModel.EditorChanged += open =>
        {
            if (!open) { window.VirtualKeyboard.Hide(); return; }
            window.Application.Dispatcher.TryPost(() =>
            {
                if (!console.ViewModel.EditorOpen) return;
                window.Context.TryFocus(input);
                input.Select(0, input.Text.Length);
                window.VirtualKeyboard.TryShow(input, out _, options);
            });
        };
        // Grid specs are ordinary CLR setters. Keep the DSL layout and adjust it only at the breakpoint.
        var monitor = console.Find<Grid>("Monitor");
        var header = console.Find<Grid>("TableHeader");
        var review = console.Find<Grid>("ReviewKeys");
        var defaults = (monitor.RowSpec, header.ColumnSpec, Review: review.ColumnSpec);
        var dashboard = console.Find<Grid>("Dashboard");
        var reviewBody = console.Find<Grid>("ReviewBody");
        var limitColumns = (Grid)console.Find<ComponentHost>("LimitsEditor").MountedComponent!.Root;
        var programColumns = console.Find<ComponentHost>("Programs").MountedComponent!.Find<Grid>("ProgramColumns");
        bool compact = false, midSize = false;
        void Resize()
        {
            bool small = window.ClientSize.Height < 575 || window.ClientSize.Width < 960;
            bool wide = window.ClientSize.Width >= 1260 && window.ClientSize.Height >= 700;
            bool medium = wide && window.ClientSize.Width < 1520;
            if (compact == small && console.ViewModel.Wide == wide && midSize == medium) return;
            midSize = medium;
            console.ViewModel.Wide = wide;
            dashboard.ColumnSpec = wide ? "3*,2*" : "*,0";
            reviewBody.ColumnSpec = wide ? "3*,2*" : "*,0";
            limitColumns.ColumnSpec = medium ? "310,490,*" : wide ? "360,680,*" : "310,*,0";
            programColumns.ColumnSpec = wide ? "*,*,*" : "*,*,0";
            compact = small;
            monitor.RowSpec = small ? "40,*,36,68" : wide && !medium ? "76,*,68,100" : defaults.RowSpec;
            header.ColumnSpec = small || medium ? "52,*,92,114,84,86" : defaults.ColumnSpec;
            review.ColumnSpec = small ? "80,80,80,80,*,122,122" : defaults.Review;
            foreach (string row in new[] { "RowA", "RowB", "RowC", "RowD" })
                if (console.Find<ComponentHost>(row).MountedComponent is { } component)
                    component.Find<Grid>("Cells").ColumnSpec = header.ColumnSpec;
        }
        Resize();
        return console.Root.Observe(Control.BoundsProperty, _ => window.Application.Dispatcher.TryPost(Resize));
    }
}
