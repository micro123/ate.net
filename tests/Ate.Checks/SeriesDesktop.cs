using System.Text;
using Ate;
using Ate.Controls;
using Ate.DeviceSdk;
using Ate.Devices;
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
    private static void CsvCases(string path)
    {
        foreach (var text in new[] { "value\n0\n1\n-.25\n", "0\r\n1e0\r\n-2.5e-1", "index,value\n0,0\n1,1\n2,-.25" })
        {
            File.WriteAllText(path,text,new UTF8Encoding(true));
            Check(WaveCsv.Read(path).SequenceEqual([0,1,-.25]),"valid sample input");
        }
        foreach (var text in new[] { "", "value\n1", "0,2\n1,2", "1\nNaN", "1\n0\n\n", "0\nInfinity",
            "value\n=1\n0", "1\n-1.01", "0\n0\0", "index,value\n0,0\n2,1", "index,value\n0,0\n1,1,2",
            "0\n1\n\n0", string.Concat(Enumerable.Repeat("0\n",8193)) })
        {
            File.WriteAllText(path,text);
            Reject(() => WaveCsv.Read(path));
        }
        File.WriteAllBytes(path,[48,10,0xff]);
        Reject(() => WaveCsv.Read(path));
        File.WriteAllBytes(path,new byte[256*1024+1]);
        Reject(() => WaveCsv.Read(path));
        File.Delete(path);
        Console.WriteLine("CSV · strict UTF-8, both layouts, row errors and budgets passed");
    }

    internal static void SeriesDesktop(string root,string[] args)
    {
        Directory.CreateDirectory(root);
        bool compact = args.Contains("--compact");
        string Fixture(string name) => Path.Combine(AppContext.BaseDirectory,"Fixtures","Devices",name);
        string source = Fixture("gain-box.atedevice");
        string output = Path.Combine(root,"roundtrip.atedevice");
        string csv = Path.Combine(root,"wave.csv");
        CsvCases(csv);
        var deskRoot = Path.Combine(root,"desk");
        var draft = Path.Combine(root,"series.atebench");
        var extension = Path.Combine(root,"series.ateext");
        TestSession ui = null!;
        TestSession Open(Func<Control> build) => TestSession.Start("系列驱动",build,
            compact ? 800 : 1280,compact ? 520 : 1024,BackendKind.Offscreen,initialize:a => a.Theme = ConsoleBindings.StudioTheme());
        T Find<T>(string name) where T : Control => (T)Locator.ByName(name).Find(ui.Context);
        void Show(Control item)
        {
            ui.WaitForIdle();
            for (var p = item.Parent; p != null; p = p.Parent)
                if (p is ScrollViewer viewer) viewer.BringIntoView(item);
            ui.WaitForIdle();
        }
        void Use(string key)
        {
            Show(Find<Control>(key));
            ui.Click(Locator.ByName(key));
            ui.WaitForIdle();
        }
        string Text(string name) => ui.State(Locator.ByName(name)).Text;
        void Type(string key,string value)
        {
            Show(Find<Control>(key));
            ui.Focus(Locator.ByName(key));
            ui.PressKey(Key.A,KeyModifiers.Ctrl);
            ui.CommitText(value);
            ui.WaitForIdle();
        }
        void Pick(string key,int index)
        {
            var combo = Find<ComboBox>(key);
            Show(combo);
            ui.Focus(Locator.ByName(key));
            int delta = index - combo.SelectedIndex;
            for (int i = 0; i < Math.Abs(delta); i++) ui.PressKey(delta < 0 ? Key.Up : Key.Down);
            ui.WaitForIdle();
            Check(combo.SelectedIndex == index,key+" expected "+index+" got "+combo.SelectedIndex);
        }
        void Capture(string name)
        {
            if (!args.Contains("--capture")) return;
            ui.WaitForIdle();
            var pixels = ui.Window.PixelSize;
            using var image = File.Create(Path.Combine("build","validation",name+(compact?"-small":"")+".png"));
            PngImage.Write(image,(int)pixels.Width,(int)pixels.Height,ui.Screenshot());
        }
        DriverWorkspace driver = null!;
        using (ui = Open(() =>
        {
            driver = new(root,Application.Current!.Dispatcher,(kind,_) => kind switch
            {
                DriverFile.ImportType => source, DriverFile.ExportType => output, DriverFile.Pack => extension, _ => draft
            });
            return driver.Content;
        }))
        {
            Use("ImportType");
            Check(Text("专属型号7") == "extended" && Text("型号名称2") == "扩展仿真" && Text("可选数值1") == "1,2,4",
                "imported method ownership and options");
            Use("ExportType");
            Check(File.Exists(output) && LineDefinition.Import(File.ReadAllBytes(output)).Encode() == ExampleType("gain-box").Encode(),
                Text("TypeStatus"));
            Type("专属型号7","unknown");
            Use("GenerateDriver");
            Check(Text("TypeStatus").Contains("diagnose"),Text("TypeStatus"));
            Type("专属型号7","extended");
            Use("AddTypeModel");
            Type("型号标识4","secondary");
            Type("型号名称4","补充型号");
            Use("AddTypeLimit");
            Type("限制型号6","secondary");
            Type("限制方法6","setGain");
            Type("可选数值6","2,4");
            Type("型号初值6","2");
            Capture("driver-models");
            Use("GenerateDriver");
            Check(driver.Snapshot().Link.Model == "basic",Text("MethodStatus"));
            Check(Find<ComboBox>("调试方法").Items!.Count == 4 && Find<ComboBox>("参数选项").Items!.Count == 3,"basic method list");
            Pick("参数选项",2);
            Check(driver.Snapshot().Input == 4,"sample input from enum");
            Pick("设备型号",1);
            Check(Find<ComboBox>("调试方法").Items!.Count == 5 && Find<ComboBox>("参数选项").Items!.Count == 4,"extended method list");
            Pick("调试方法",4);
            Check(driver.Snapshot().Method == "diagnose","dedicated action");
            Use("RunMethod");
            Until(ui,() => !driver.Busy,() => Text("MethodStatus"));
            Check(Text("MethodStatus").StartsWith("diagnose") && Text("MethodStatus").Contains("已完成"),Text("MethodStatus"));
            Pick("设备型号",3);
            Check(driver.Snapshot() is { Method:"setGain",Input:2 } && Find<ComboBox>("参数选项").Items!.Count == 2 &&
                Find<ComboBox>("调试方法").Items!.Count == 4,"future model never inherits exclusive command");
            void Review(string label)
            {
                var b = Locator.ByType<Button>().All(ui.Context).Cast<Button>().Single(b => b.Text == label && b.IsEffectivelyVisible);
                Show(b);
                Click(ui,b);
            }
            Use("DriverCollaboration");
            Review("允许提案补齐    setGain");
            Review("返回驱动编辑器");
            Pick("设备型号",0);
            Use("DriverCollaboration");
            Check(Locator.ByType<TextBlock>().All(ui.Context).Cast<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text=="未共享"),
                "switching model revokes MCP grant");
            Review("返回驱动编辑器");
            Use("PackDriver");
            var gain = DriverPackage.Read(extension);
            DeviceExtensionStore.Local.Update(c => c.Install(gain).Enable(gain.Driver.Digest,DeviceAudience.Both));
            source = Fixture("wave-generator.atedevice");
            Use("ImportType");
            Check(Text("正弦码") == "0" && Text("首槽码") == "36","waveform codes");
            Use("GenerateDriver");
            Check(driver.Snapshot().Definition == ExampleType("wave-generator").Encode(),"waveform generation retains full model");
            Pick("设备型号",1);
            Check(driver.Snapshot().Method == "setFrequency" && driver.Snapshot().Input == 1000,"restricted model selected");
            Use("SaveDriver");
            Pick("设备型号",0);
            Use("OpenDriver");
            Check(driver.Snapshot().Link.Model == "basic" && driver.Snapshot().Method == "setFrequency","model saved");
            InstallLine(driver.Snapshot());
        }
        Console.WriteLine("Driver editor · typed caps, round trip, opted-in command, active selection, scoped sharing and draft model passed");
        VisualDesk desk = null!;
        string file = Path.Combine(root,"bench.atevis");
        string profile = Path.Combine(root,"bench.atestations");
        using (ui = Open(() =>
        {
            desk = new(deskRoot,Application.Current!.Dispatcher)
                { ChooseWaveCsv = () => csv, ChooseStations = _ => profile };
            return desk.Shell.Root;
        }))
        {
            Panel Panel(string key) => (Panel)desk.Shell.Find<ScrollViewer>(key).Content!;
            void Choose(string key,string name)
            {
                ui.WaitForIdle();
                if (key == "Tabs") StudioNavigation.Reveal(ui, desk, name);
                var button = Panel(key).Children.OfType<Button>().SingleOrDefault(b => b.Text == name || b.Name == name)
                    ?? throw new InvalidOperationException(key+" / "+name+" / "+desk.Status);
                Show(button);
                Click(ui,button);
            }
            void Tool(string name) => Choose("Tools",name);
            void Apply(string name) => Choose("Inspector",name);
            Choose("Tabs","产品模板");
            Choose("Board","空白设备工程");
            Tool("添加 · 可编程增益盒");
            Type("RoleId","amp");
            Check(Find<ComboBox>("RoleModel").SelectedIndex == 0,"new role default model");
            Apply("添加角色");
            Tool("返回测试序列");
            Check(!Panel("Tools").Children.OfType<Button>().Any(b => b.Name == "DeviceTool.amp.diagnose"),
                "palette filters exclusive operation");
            Tool("DeviceTool.amp.setGain");
            Check(Find<ComboBox>("StepOption").Items!.Count == 3,"step shows allowed options");
            Pick("StepOption",1);
            Apply("应用参数");
            Check(desk.Project.Blocks.Single().Value == 2,"gain step applied "+desk.Status);
            Tool("DeviceTool.amp.readGain");
            Tool("报告数值");
            Choose("Tabs","设备角色");
            Tool("工位与仪器…");
            var host = desk.Shell.Find<Border>("StationSettings");
            var station = (StationEditor)host.Child!;
            station.CountInput.Text = "2";
            Click(ui,station.Generate);
            station.ParallelInput.Text = "2";
            Pick("StationModel.S02",1);
            Click(ui,station.Export);
            Check(File.Exists(profile),station.Feedback.Text);
            Click(ui,station.ApplyKey);
            Check(!host.Visible && desk.Stations?.Schema == 3 &&
                desk.Stations.Mappings.Single(m => m.Ports.ContainsKey("S02")).Connection?.Model == "extended",
                "station model persisted "+station.Feedback.Text);
            var common = RunPackage.Open(RunPackage.Publish(root,desk.Project)).WithStations(StationProfile.Read(profile));
            Check(common.Visual != null,"common actions available with station overrides");
            Tool("添加 · 任意波信号源");
            Type("RoleId","stim");
            Pick("RoleModel",1);
            Apply("添加角色");
            Tool("返回测试序列");
            Check(!Panel("Tools").Children.OfType<Button>().Any(b => b.Name == "DeviceTool.stim.selectWave"),
                "basic source omits waveform commands");
            Choose("Tabs","设备角色");
            Tool("stim  ·  任意波信号源");
            Pick("RoleModel",0);
            Use("ManageWaves");
            Check(!host.Visible && desk.Status.Contains("请先应用设备角色更改") && Find<ComboBox>("RoleModel").SelectedIndex == 0,
                "opening bank cannot discard unapplied role settings");
            Apply("应用更改");
            var original = desk.Project;
            Use("ManageWaves");
            Use("WavePulse");
            Check(Find<PeriodicWavePlot>("WavePlot").Points[0] == 1,"pulse preset");
            Use("WaveSine");
            Check(Math.Abs(Find<PeriodicWavePlot>("WavePlot").Points[16] - 1)<1e-12,"sine preset");
            Type("WaveCount","32");
            Use("WaveTriangle");
            var plot = Find<PeriodicWavePlot>("WavePlot");
            Check(plot.Points.Length == 32 && plot.Points[8] == 1 && plot.Points[24] == -1,"triangle preset");
            Show(plot);
            var rect = plot.WindowBounds;
            double x = rect.X+44, y = rect.Y+17, w = rect.Width-76, h = rect.Height-49;
            ui.Drag(x+.25*w,y+.75*h,x+.75*w,y+.25*h,steps:2);
            Check(plot.Points[8] < -.48 && plot.Points[24] > .48 && Math.Abs(plot.Points[12]+.25)<.02 &&
                Math.Abs(plot.Points[20]-.25)<.02,"fast draw connects skipped points "+string.Join(",",plot.Points.ToArray()));
            ui.Drag(x+.75*w,y+.75*h,x+.25*w,y+.25*h,steps:2);
            Check(plot.Points[12]>.22 && plot.Points[20]<-.22,"reverse stroke");
            Type("WaveIndex","8");
            Type("WaveValue","0.3125");
            Use("WritePoint");
            Check(plot.Points[8] == .3125,"precise edit");
            Type("WaveValue","1.25");
            Use("WritePoint");
            Check(plot.Points[8] == .3125 && Text("WaveStatus").Contains("归一"),"invalid point cannot change sample");
            Use("CancelWave");
            Check(!host.Visible && desk.Project == original,"cancel drops edits");
            Use("ManageWaves");
            Type("WaveSlot","64");
            Type("WaveName","三角校准");
            File.Copy(Fixture("triangle.csv"),csv);
            Use("ImportWave");
            plot = Find<PeriodicWavePlot>("WavePlot");
            Check(plot.Points.SequenceEqual([0,1,0,-1]),"import preview "+Text("WaveStatus"));
            Capture("wave-editor");
            File.WriteAllText(csv,"index,value\n0,1\n1,1.1");
            Use("ImportWave");
            Check(Text("WaveStatus").Contains("第 3 行") && plot.Points.SequenceEqual([0,1,0,-1]) && desk.Project == original,
                "line error keeps prior preview and project "+Text("WaveStatus"));
            File.Delete(csv);
            Use("ApplyWave");
            Check(!host.Visible,"wave submit");
            PeriodicWave Saved() => desk.Project.DeviceRoles!.Single(r => r.Id == "stim").Waveforms!.Single();
            var triangle = Saved();
            Check(triangle.Slot == 64 && triangle.Samples.SequenceEqual([0,1,0,-1]),"slot in project");
            Use("ManageWaves");
            Use("NewWave");
            Type("WaveSlot","64");
            Use("ApplyWave");
            Check(Text("WaveStatus").Contains("已使用") && Saved()==triangle,"new cannot overwrite");
            Use("LoadWave");
            Check(Text("WaveReferences").Contains("切换"),"switch must not discard uncommitted draft");
            Use("ConfirmWave");
            Check(Text("WaveName") == triangle.Name && Find<PeriodicWavePlot>("WavePlot").Points.SequenceEqual(triangle.Samples.AsSpan()),"restore selected slot");
            Use("RemoveWave");
            Check(Text("WaveReferences").Contains("删除槽 64") && Saved()==triangle,"delete requires confirmation");
            Use("CancelWave");
            Tool("返回测试序列");
            Tool("DeviceTool.stim.selectWave");
            Check(Find<ComboBox>("StepWave").Items!.Count == 2,"sine and role slots only");
            Pick("StepWave",1);
            Apply("应用参数");
            var selected = desk.Project.Blocks.Single(b=>b.Action?.Method=="selectWave");
            Check(selected.Value == 64 && desk.Summary(selected).Contains("三角校准"),"slot selection "+desk.Status);
            Apply("编辑任意波…");
            Use("RemoveWave");
            Check(Text("WaveStatus").Contains(selected.Id),"referenced deletion blocked");
            Use("WavePulse");
            Use("ApplyWave");
            Check(Text("WaveReferences").Contains(selected.Id) && Saved()==triangle,"replacement needs confirmation");
            Type("WaveName","方波校准");
            Check(Find<Button>("ApplyWave").IsEffectivelyVisible && !Find<Button>("ConfirmWave").Visible,"edit cancels pending decision");
            Use("ApplyWave");
            Check(Text("WaveReferences").Contains("方波校准"),"review updated definition");
            Use("ConfirmWave");
            Check(!host.Visible && Saved().Digest != triangle.Digest,"replacement applied");
            void History(bool redo)
            {
                if (!compact) Click(ui,desk.Shell.Find<Button>(redo ? "Redo" : "Undo"));
                else
                {
                    var board = desk.Shell.Find<ScrollViewer>("Board").Content!;
                    Check(ui.Context.TryFocus(board),"focus sequence");
                    ui.PressKey(redo ? Key.Y : Key.Z,KeyModifiers.Ctrl);
                    ui.WaitForIdle();
                }
            }
            History(false);
            Check(Saved()==triangle,"one undo restores wave");
            History(true);
            Check(Saved().Digest != triangle.Digest,"redo");
            History(false);
            desk.Project.Save(file);
            var reopened = VisualProject.Read(file);
            var published = RunPackage.Open(RunPackage.Publish(Path.Combine(root,"waves"),reopened));
            Check(reopened.Digest() == desk.Project.Digest() && published.Visual!.DeviceRoles!.Last().Waveforms!.Single().Digest == triangle.Digest,
                "editor to reopened package without original CSV");
        }
        Console.WriteLine("Studio · per-station models, filtered palette and options, CSV recovery, draw, slot protection, undo and reopen passed");
    }
}
