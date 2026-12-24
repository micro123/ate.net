using Ate;
using Ate.Visual;
using SimpleSharp.Gui.Controls;

internal static partial class VisualChecks
{
    internal static void ProgramUi(string root,string[] args)
    {
        using var app=new PcsWorkspace(root);
        var desk=app.Desk;
        Check(!WorkflowPage.Tree(app.Panel("Tools")).OfType<Button>().Any(b => b.Text=="应用时限"), "project option in toolbox");
        app.Page("测试环境");
        app.Choose("Tools", "执行设置");
        TextBox Timeout() => WorkflowPage.Tree(app.Panel("Board")).OfType<TextBox>().Single(t => t.Name=="ProjectTimeout");
        void ApplyTimeout() => app.Click(WorkflowPage.Tree(app.Panel("Board")).OfType<Button>().Single(t => t.Text=="应用时限"));
        Timeout().Text = "0";
        ApplyTimeout();
        Check(desk.Project.TimeoutMinutes == null && desk.Status.Contains("1440"), "invalid time limit");
        Timeout().Text = "28";
        ApplyTimeout();
        Check(desk.Project.TimeoutMinutes == 28, "project time limit");
        app.Button("Undo");
        Check(desk.Project.TimeoutMinutes == null, "undo time limit");
        app.Choose("Tools","设备需求");
        app.Choose("Board","打开直流模块 · 环境与参数化测试项示例");
        Check(desk.Project.Program!=null && desk.Page=="测试流程","new program "+desk.Status);
        if(args.Contains("--capture")) app.Capture("program-flow");
        var fields=app.Panel("Inspector").Children.OfType<TextBox>().ToArray();
        fields[2].Text="0.25";
        app.Choose("Inspector","应用调用");
        Check(desk.Project.Program!.Flow.Main[0].Arguments?["current"]=="0.25","edit call "+desk.Status);
        app.Page("测试项库");
        if(args.Contains("--capture")) app.Capture("program-item");
        var trial=app.Panel("Board").Children.OfType<Grid>().SelectMany(g=>g.Children)
            .OfType<Button>().Single(b=>b.Text=="引用与试跑");
        app.Click(trial);
        app.Choose("Board","试跑测试项");
        Check(desk.Pending.Wait(30000),"trial timeout");
        app.Ui.WaitForIdle();
        Check(desk.Status.Contains("Pass"),"trial "+desk.Status);
        app.Choose("Tools","扩展与依赖");
        app.Page("测试环境");
        app.Choose("Tools","设备与接线");
        if(args.Contains("--capture")) app.Capture("program-devices");
        app.Page("测试序列");
        app.Page("测试流程");
        app.Choose("Tools","复制为新入口");
        Check(desk.Project.Program!.OtherFlows==null,"duplicate entry title rejected");
        app.Page("测试流程");
        var flowTitle=app.Panel("Tools").Children.OfType<TextBox>().Last();
        flowTitle.Text="快速验证";
        app.Choose("Tools","复制为新入口");
        Check(desk.Project.Program!.Flow.Title=="快速验证" && desk.Project.Schema==8,"new entry "+desk.Status);
        app.Choose("Tools","出厂测试");
        Check(desk.Project.Program!.Flow.Title=="出厂测试","entry selection");
        app.Button("Save");
        var file=Directory.GetFiles(Path.Combine(root,"visual"),"*.atevis").Single();
        app.Open(file);
        Check(desk.Project.Program!.Flow.Main[0].Arguments?["current"]=="0.25","reopen");
        app.Button("Publish");
        Check(desk.Pending.Wait(30000),"publish timeout");
        app.Ui.WaitForIdle();
        Check(desk.LastPackage!=null,"publish "+desk.Status);
        var profile=new StationProfile(["A","B"],StationMode.Batch,2,[]);
        foreach(var runner in new[]{"Ate.Runner","Ate.Runner.Headless"})
        {
            var results=StationChecks.DeviceRunner(runner,desk.LastPackage!,profile,Path.Combine(root,runner)).GetAwaiter().GetResult();
            foreach(var result in results)
            {
                var calls=result.Run.Steps.Select(s=>s.Outputs.GetValueOrDefault("program")?.Text??"").ToArray();
                Check(calls.Count(s=>s.Contains("R.light.voltage"))==1 && calls.Count(s=>s.Contains("R.full.voltage"))==1,runner+" call path");
                Check(result.Run.Steps.Single(s=>s.Outputs.GetValueOrDefault("node")?.Text=="p__5_light_load")
                    .Outputs["value"].Number==0.25,runner+" parameter");
            }
        }
        app.Page("产品模板");
        app.Choose("Board","温度与电压 · 分时采集");
        Check(desk.Project.Name=="SensorSharing" && desk.Project.Program!.Environment.Segmented,"sensor example");
        app.Page("测试环境");
        app.Choose("Tools","设备与接线");
        foreach(var (caption,scope) in new[]{
            ("全部按操作分时",ResourceLifetime.Operation),("全部恢复整程占用",ResourceLifetime.Run),
            ("全部按测试项分时",ResourceLifetime.Item)})
        {
            app.Choose("Inspector",caption);
            var env=desk.Project.Program!.Environment;
            Check(env.Segmented==(scope!=ResourceLifetime.Run) && env.Resources.Length==2 &&
                env.Resources.All(r=>r.Lifetime==scope),caption+" "+desk.Status);
        }
        app.Button("Publish");
        Check(desk.Pending.Wait(30000),"sensor publish timeout");
        app.Ui.WaitForIdle();
        var wiring=StationProfile.Read("examples/stations/sensors-2.atestations");
        foreach(var runner in new[]{"Ate.Runner","Ate.Runner.Headless"})
        {
            var results=StationChecks.DeviceRunner(runner,desk.LastPackage!,wiring,Path.Combine(root,"sensors-"+runner))
                .GetAwaiter().GetResult();
            Check(results.Length==2 && results.All(r=>r.Run.Steps.Any(s=>
                s.Outputs.GetValueOrDefault("method")?.Text=="readTemperature" &&
                s.Outputs["deviceReading"].Fields["temperature"].Number==23.5)),runner+" passive probe evidence");
        }
        app.Page("产品模板");
        app.Choose("Board","上电与关断 · 设备占用块");
        app.Page("测试项库");
        app.Click(app.Panel("Board").Children.OfType<Grid>().SelectMany(g=>g.Children)
            .OfType<Button>().Single(b=>b.Text=="测试步骤"));
        app.Choose("Tools","设备占用块…");
        var ranges=app.Panel("Inspector").Children.OfType<TextBox>().Single();
        Check(ranges.Text.Contains("power setV read"),"original blocks");
        ranges.Text="first setV read\nsecond supplyOff zero";
        app.Choose("Inspector","应用占用范围");
        Check(desk.Project.Program!.Items.Single().DeviceRanges().StartsWith("first "),"edit ranges "+desk.Status);
        app.Button("Publish");
        Check(desk.Pending.Wait(30000),"output publish timeout");
        app.Ui.WaitForIdle();
        var outputPlan=StationProfile.Read("examples/stations/output-blocks-2.atestations") with {Mode=StationMode.Batch};
        foreach(var runner in new[]{"Ate.Runner","Ate.Runner.Headless"})
        {
            var results=StationChecks.DeviceRunner(runner,desk.LastPackage!,outputPlan,Path.Combine(root,"outputs-"+runner))
                .GetAwaiter().GetResult();
            Check(results.Length==2 && results.All(r=>r.Run.Steps.Any(s=>
                s.Outputs.GetValueOrDefault("node")?.Text=="p__5_cycle_first")),runner+" output blocks");
        }
        Console.WriteLine("Studio program workspace and both Runner processes passed.");
    }
}
