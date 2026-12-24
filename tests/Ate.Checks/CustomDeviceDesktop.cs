using Ate;
using Ate.Extensions;
using Ate.Simulation;
using Ate.Views;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class StationChecks
{
    internal static void CustomDeviceDesktop(string root,string[] args)
    {
        Directory.CreateDirectory(root);
        string example = Path.Combine(AppContext.BaseDirectory,"Fixtures","Devices","fy3900.atedevice");
        string selectedType = example;
        string draft = Path.Combine(root,"draft.atebench"), type = Path.Combine(root,"new.atedevice"),
            extension = Path.Combine(root,"new.ateext");
        DriverWorkspace driver = null!;
        bool compact = args.Contains("--compact");
        using (var ui = TestSession.Start("非标准设备", () =>
        {
            driver = new(root, Application.Current!.Dispatcher, (kind, _) => kind switch
            {
                DriverFile.ImportType => selectedType, DriverFile.Pack => extension, DriverFile.ExportType => type, _ => draft
            });
            return driver.Content;
        }, compact ? 800 : 1280, compact ? 520 : 1024, BackendKind.Offscreen,
            initialize: a => a.Theme = ConsoleBindings.StudioTheme()))
        {
            void Use(string name)
            {
                ui.WaitForIdle();
                ui.Click(Locator.ByName(name));
                ui.WaitForIdle();
            }
            string Text(string name) => ui.State(Locator.ByName(name)).Text;
            void Type(string name,string value)
            {
                ui.Focus(Locator.ByName(name));
                ui.PressKey(Key.A,KeyModifiers.Ctrl);
                ui.CommitText(value);
                ui.WaitForIdle();
            }
            void Capture(string name)
            {
                if (!args.Contains("--capture")) return;
                var pixels = ui.Window.PixelSize;
                using var output = File.Create(Path.Combine("build","validation",name+(compact?"-small":"")+".png"));
                PngImage.Write(output,(int)pixels.Width,(int)pixels.Height,ui.Screenshot());
            }
            Use("DefineType");
            Use("GenerateDriver");
            Check(Text("TypeStatus").Contains("动作"),"empty type rejected");
            Use("AddTypeField");
            Use("AddTypeMethod");
            Type("类型名称","温度采样盒");
            Type("类型标识","case-probe");
            Type("单位1","degC");
            Type("初值1","25.5");
            Type("行命令2","TEMP?");
            Use("ExportType");
            Check(File.Exists(type),Text("TypeStatus"));
            var custom = LineDefinition.Import(File.ReadAllBytes(type));
            Use("GenerateDriver");
            Check(driver.Snapshot().Definition == custom.Encode(),"new type");
            var end = ui.State(Locator.ByName("结束符"));
            Check(end.Text == "LF" && end.Properties["enabled"] is false,"fixed LF framing");
            Use("RunMethod");
            Until(ui,()=>!driver.Busy,()=>Text("MethodStatus"));
            Check(Text("MethodStatus").Contains("25.5"),Text("MethodStatus"));
            var before = driver.Snapshot();
            selectedType = Path.Combine(root,"invalid.atedevice");
            File.WriteAllText(selectedType,"{\"invalid\":1}");
            Use("ImportType");
            Check(Text("MethodStatus").Contains("无效") && driver.Snapshot() == before, "invalid import keeps the current draft");
            selectedType = example;
            Use("ImportType");
            Check(Text("回读整数位1") == "8", "imported numeric response width");
            Capture("device-definition");
            Use("GenerateDriver");
            var original = driver.Snapshot();
            Check(original.Definition == ExampleType("fy3900").Encode(),"type import");
            Use("CheckDriver");
            Check(Text("MethodStatus").Contains("7 个方法"),Text("MethodStatus"));
            Use("SaveDriver");
            Use("OpenDriver");
            Check(original == driver.Snapshot(),"custom draft roundtrip");
            Capture("device-draft");
            Use("PackDriver");
            Check(File.Exists(extension) && DriverPackage.Read(extension).Driver == original.Check(),Text("MethodStatus"));
            var ordinaryFile=extension;
            extension=Path.Combine(root,"request.ateext");
            selectedType=Path.Combine(AppContext.BaseDirectory,"Fixtures","Devices","range-meter.atedevice");
            Use("ImportType");
            Use("GenerateDriver");
            Use("RequestLeases");
            Use("PackDriver");
            Check(DriverPackage.Read(extension).Driver.RequestLeases,"lease request missing");
            extension=ordinaryFile;
        }
        Console.WriteLine("Driver editor · new, invalid, type export, simulation, FY3900 import, draft and v2 packaging passed");
        if (compact) return;
        VisualDesk desk = null!;
        using (var ui = TestSession.Start("设备角色", () =>
        {
            desk = new(Path.Combine(root,"studio"),Application.Current!.Dispatcher) { ChooseDeviceExtension = () => extension };
            return desk.Shell.Root;
        },1360,900,BackendKind.Offscreen, initialize:a=>a.Theme=ConsoleBindings.StudioTheme()))
        {
            Panel Panel(string key) => (Panel)desk.Shell.Find<ScrollViewer>(key).Content!;
            void Use(string key,string name)
            {
                ui.WaitForIdle();
                if (key == "Tabs") StudioNavigation.Reveal(ui, desk, name);
                var button = Panel(key).Children.OfType<Button>().SingleOrDefault(b=>b.Text==name || b.Name==name)
                    ?? throw new InvalidOperationException(name+" "+desk.Status);
                desk.Shell.Find<ScrollViewer>(key).BringIntoView(button);
                Click(ui,button);
            }
            Use("Tabs","设备扩展");
            Use("Tools","安装驱动包…");
            Panel("Inspector").Children.OfType<ComboBox>().Single().SelectedIndex = 2;
            Use("Inspector","授权并启用此版本");
            Use("Tabs","产品模板");
            Use("Board","空白设备工程");
            Use("Tools","添加 · 函数信号发生器");
            Check(Panel("Inspector").Children.OfType<ComboBox>().Any(c => c.Text == "LF" && !c.IsEnabled),
                "role uses the same fixed line ending");
            Panel("Inspector").Children.OfType<TextBox>().Single(t=>t.Name=="RoleId").Text = "generator";
            Use("Inspector","添加角色");
            Use("Tools","返回测试序列");
            Use("Tools","DeviceTool.generator.setFrequency");
            Use("Tools","DeviceTool.generator.readFrequency");
            Check(desk.Project.Blocks.Length == 2 && desk.Project.Blocks.All(n=>n.Device=="generator" && n.Unit=="Hz"),desk.Status);
            Use("Tools","报告数值");
            Check(desk.Project.Blocks.Last().Input == desk.Project.Blocks[1].Id &&
                desk.Project.Blocks.Last().Unit == "Hz", "bind typed feedback to the report");
            VisualRun.Check(desk.Project);
            var published = RunPackage.Publish(root,desk.Project);
            Check(RunPackage.Open(published).Visual!.Schema==5,"published custom type");
        }
        Console.WriteLine("Offscreen Studio · install, grant, add role, insert typed tools and publish passed");
    }
}
