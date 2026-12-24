using Ate;
using Ate.Controls;
using Ate.Devices;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class StationChecks
{
    internal static void CompositeUi(string root,string output,string[] args)
    {
        Directory.CreateDirectory(root);
        var modelPath=Path.Combine(root,"model.atemodel");
        var jsPath=Path.Combine(root,"driver.js");
        var stations=Path.Combine(root,"bench.atestations");
        var compact=args.Contains("--compact");
        VisualDesk desk=null!;
        using var ui=TestSession.Start("ATE.NET Studio",()=>{
            desk=new(root,Application.Current!.Dispatcher)
            {
                ExportComposite=(_,js)=>js?jsPath:modelPath,ChooseComposite=()=>modelPath,ChooseStations=_=>stations
            };
            return desk.Shell.Root;
        },compact?1280:1600,compact?720:960,BackendKind.Offscreen,initialize:a=>a.Theme=ConsoleBindings.StudioTheme());
        IEnumerable<Control> Tree(Control c)
        {
            if(!c.Visible) yield break;
            yield return c;
            if(c is ContainerControl group)
                foreach(var child in group.Children)
                    foreach(var item in Tree(child)) yield return item;
        }
        ScrollViewer Area(string id)=>desk.Shell.Find<ScrollViewer>(id);
        T Find<T>(string id,string area="Board") where T:Control =>
            Tree(Area(area).Content!).OfType<T>().FirstOrDefault(c=>c.Name==id || c is Button b && b.Text==id)
                ??throw new InvalidOperationException($"找不到 {area}/{id} · {desk.Status}");
        void Use(string id,string area="Board")
        {
            ui.WaitForIdle();
            if (area == "Tabs") StudioNavigation.Reveal(ui, desk, id);
            var c=Find<Control>(id,area);
            Area(area).BringIntoView(c);
            Click(ui,c);
        }
        void Pick(string id,int value,string area="Board")
        {
            Find<ComboBox>(id,area).SelectedIndex=value;
            ui.WaitForIdle();
        }
        void Tool(string name)=>Use(name,"Tools");
        void Prop(string name)=>Use(name,"Inspector");
        bool Has(string text)=>Tree(Area("Board").Content!).OfType<TextBlock>().Any(t=>t.Text.Contains(text));
        void Shot(string name)
        {
            if(!args.Contains("--capture")) return;
            ui.WaitForIdle();
            var pixels=ui.Window.PixelSize;
            using var stream=File.Create(Path.Combine(output,"composite-"+name+(compact?"-compact":"")+".png"));
            PngImage.Write(stream,(int)pixels.Width,(int)pixels.Height,ui.Screenshot());
        }

        Use("组合设备","Tabs");
        Shot("rules");
        Check(Has("可并用") && Has("互斥"),"default M2 / "+desk.Status);
        var m=Find<CheckBox>("Group.p1.0.monitor");
        var c=Find<CheckBox>("Group.p1.1.monitor");
        Check(m.IsChecked && c.IsChecked && Math.Abs(m.WindowBounds.X-c.WindowBounds.X)<1,"matrix alignment");
        Check(ui.Context.TryFocus(m),"keyboard focus");
        ui.PressKey(Key.Space);
        ui.WaitForIdle();
        Check(Has("还需选择 1 项"),"incomplete row");
        Prop("应用型号到工程");
        Check(desk.Project.Composition==null && desk.Status.Contains("还需选择"),"draft bypass");
        Use("Group.p1.0.monitor");
        Use("＋ 添加组合");
        Check(Has("还需选择 2 项"),"new group");
        Use("Group.p1.2.dc");
        Use("Group.p1.2.load");
        Check(Find<Button>("Try.p1").IsEnabled,"combined supply/load");
        Use("全部互斥");
        Check(Has("原组合已停用"),desk.Status);
        Use("指定组合");
        Check(Find<CheckBox>("Group.p1.2.load").IsChecked,"retained disabled rows");
        Use("RemoveGroup.2");
        Pick("TrialSecond",3);
        Check(Has("40 W"),"240 W exceeds budget");
        Use("Locate.p2");
        var limit=Find<TextBox>("CompositePower");
        limit.Text="240";
        ui.WaitForIdle();
        Check(Has("可并用"),"live power result");
        limit.Text="200";
        Tool("P1  ·  并用组合");
        Pick("TrialSecond",4);
        Check(Has("可并用"),"budget boundary");
        Pick("TrialSecond",1);
        Check(Find<Button>("Try.p1").IsEnabled && Has("未提供直流监测"),"local monitoring");
        Tool("功能与端口");
        Pick("TrialSecond",0);
        Pick("CompositeSharing",0);
        Check(Has("只能启用一个端口"),"shared power stage");
        Pick("CompositeSharing",1);
        Use("Function.p1.monitor");
        Use("取消");
        Check(Find<CheckBox>("Function.p1.monitor").IsChecked,"cancel port change");
        Use("新增端口");
        Use("Function.p3.ac");
        Check(Find<CheckBox>("Function.p3.ac").IsChecked,"new port");
        Pick("CompositeModel",0,"Tools");
        Pick("TrialTiming",1);
        Check(Has("可分时"),"M1 forward");
        Pick("TrialTiming",2);
        Check(Has("未声明"),"M1 reverse");
        Use("Locate.p1");
        Use("Switch.p1.load");
        Check(Has("可分时"),"M1 reverse activation");
        Pick("CompositeModel",1,"Tools");
        Tool("功能与端口");
        Check(Find<CheckBox>("Function.p3.ac").IsChecked,"draft survives model switch");
        Prop("导出型号…");
        Check(CompositeDraft.Load(modelPath).Ports.Length==3,"export model");
        Tool("JS 模板");
        Use("导出 JS…");
        Check(File.ReadAllText(jsPath).Contains("p3_ac_setFrequency"),"export JS");
        Prop("应用型号到工程");
        Check(desk.Project.Composition?.Models.Single().Ports.Length==3,"applied model "+desk.Status);
        Click(ui,desk.Shell.Find<Button>("Undo"));
        Check(desk.Project.Composition==null,"undo composite");
        Click(ui,desk.Shell.Find<Button>("Redo"));
        Check(desk.Project.Composition?.Models.Single().Ports.Length==3,"redo composite");
        Tool("P1  ·  并用组合");
        Prop("导入型号…");
        Use("确认修改");
        Use("Try.p2");
        Check(desk.Project.Name=="CompositeDemo" && desk.Project.Composition!.Bindings.Length==2,desk.Status);
        VisualRun.Check(desk.Project);
        Console.WriteLine("PASS offscreen matrix, preview, power, handoff, JS, import, undo and example");

        Use("组合设备","Tabs");
        Tool("设备需求");
        Shot("requirements");
        Use("Require.supply");
        Use("Require.load");
        Pick("RequirePlacement",2);
        Use("添加关系");
        Check(desk.Status.Contains("不同") && desk.Project.Composition!.Requirements.Length==1,"incompatible placement "+desk.Status);
        Use("角色绑定");
        Pick("BindingRole",1);
        Check(!Find<Button>("Bind.m2.p1").IsEnabled && !Find<Button>("Bind.m2.p2").IsEnabled &&
            Has("互斥"),"p1 must be unavailable");
        Shot("bindings");
        Prop("工位与仪器…");
        var host=desk.Shell.Find<Border>("StationSettings");
        var station=(StationEditor)host.Child!;
        station.CountInput.Text="2";
        Click(ui,station.Generate);
        station.ParallelInput.Text="2";
        ComboBox Selector()=>Tree(station).OfType<ComboBox>().Single(c=>c.Name=="StationPort.S02");
        Selector().SelectedIndex=1;
        station.Role.SelectedIndex=1;
        Selector().SelectedIndex=0;
        Click(ui,station.Export);
        Check(File.Exists(stations),station.Feedback.Text);
        Click(ui,station.ApplyKey);
        Check(!host.Visible && desk.Stations?.Schema==4,"station composite port mapping "+station.Feedback.Text);
        var profile=StationProfile.Read(stations);
        Check(StationPlan.For(desk.Project,profile).Port("S02","load")!.Channel=="p1","station override");
        var saved=Path.Combine(root,"project.atevis");
        desk.Project.Save(saved);
        var reopened=VisualProject.Read(saved);
        Check(reopened.Schema==9 && reopened.Composition?.Find("load")?.Port=="p2","save and reload");
        using var package=RunPackage.Open(RunPackage.Publish(root,reopened)).WithStations(profile);
        Check(package.Visual!.Schema==9,"published version");
        Console.WriteLine("PASS project roles, station editing, save/reload and runner binding");

        Use("产品模板","Tabs");
        Use("空白设备工程");
        Tool("组合设备与环境需求");
        Use("编辑需求");
        Prop("添加到工程");
        Pick("RequiredFunction",2,"Inspector");
        Prop("添加到工程");
        Check(desk.Project.DeviceRoles?.Length==2 && desk.Project.Composition?.Models.Length==0,desk.Status);
        Use("Require.supply");
        Use("Require.load");
        Pick("RequirePlacement",1);
        Use("添加关系");
        Check(Has("待绑定"),"same-device requirement before binding "+desk.Status);
        var pending=desk.Project;
        pending.Save(saved);
        Reject(()=>StationPlan.For(VisualProject.Read(saved)));
        Use("角色绑定");
        Pick("BindingRole",0);
        Check(!Find<Button>("Bind.m1.p1").IsEnabled && Has("无法同时满足"),"M1 cannot satisfy the pending load");
        Use("Bind.m2.p1");
        Check(desk.Project.Composition?.Find("supply")?.Port=="p1","supply "+desk.Status);
        Pick("BindingRole",1);
        Check(!Find<Button>("Bind.m2.p1").IsEnabled && Find<Button>("Bind.m2.p2").IsEnabled,"role capability filtering");
        Use("SuitableOnly");
        Check(!Tree(Area("Board")).OfType<Button>().Any(b=>b.Name=="Bind.m2.p1"),"incompatible port filtered");
        Use("Bind.m2.p2");
        Check(desk.Project.Composition?.Find("load")?.Port=="p2","load "+desk.Status);
        Use("测试序列","Tabs");
        Tool("DeviceTool.supply.setVoltage");
        Tool("DeviceTool.supply.enableOutput");
        Tool("DeviceTool.load.setCurrent");
        Tool("DeviceTool.load.enableInput");
        Tool("DeviceTool.supply.readback");
        Tool("报告数值");
        VisualRun.Check(desk.Project);
        Check(desk.Project.Blocks.Length==6 && desk.Project.Composition!.Requirements.Single().Placement==DevicePlacement.Same,
            "manually assembled sequence "+desk.Status);
        using var authored=RunPackage.Open(RunPackage.Publish(root,desk.Project));
        Check(authored.Visual!.Composition!.Points.Length==2,"authored demand survived publishing");
        Console.WriteLine("PASS empty project, unbound demand, suitable ports, role actions and package");
    }
}
