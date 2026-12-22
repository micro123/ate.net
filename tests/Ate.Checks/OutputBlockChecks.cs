using Ate;
using Ate.Extensions;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class StationChecks
{
    internal static async Task OutputBlocks(string root)
    {
        var project=ModuleExample.OutputBlocks();
        var method=project.Program!.Items.Single();
        Reject(()=>method.ArrangeDevices("a setV read\nb enable zero"));
        Reject(()=>(project.Program with { Items=[method.ArrangeDevices("a setV read")] }).Apply(project));
        var profile=StationProfile.Read("examples/stations/output-blocks-2.atestations");
        var path=RunPackage.Publish(root,project);
        static string[] Verify(TestRunResult run)
        {
            Check(run.State==TestRunState.Completed && run.Verdict==TestVerdict.Pass,
                run.State+" "+run.Verdict+" "+string.Join(",",run.Errors));
            return run.Steps.Where(s=>s.Outputs.ContainsKey("identity")).Select(s=>s.Outputs["identity"].Text!).Distinct().Order().ToArray();
        }
        string[] ids;
        using(var package=RunPackage.Open(path).WithStations(profile))
        using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(35)))
        {
            var paused=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var a=Task.Run(()=>package.RunAsync(root,[new("A","A1")],timeout.Token,reading:e=>{
                if(e.Before && e.Block.Id.EndsWith("_judge"))
                {
                    paused.TrySetResult();
                    resume.Task.Wait(timeout.Token);
                }
            }));
            try
            {
                if(await Task.WhenAny(a,paused.Task)==a) { Verify((await a).Results.Single()); throw new Exception("no pause"); }
                Check(package.Resources.All(r=>r.State=="可用"),"block must release before judge");
                ids=Verify((await package.RunAsync(root,[new("B","B1")],timeout.Token)).Results.Single());
            }
            finally { resume.TrySetResult(); }
            var first=Verify((await a).Results.Single());
            Check(ids.Length==3 && ids.SequenceEqual(first),"physical sessions differ across batches");
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            var cancelled=(await package.RunAsync(root,[new("A","cancel")],stop.Token,reading:e=>{
                if(!e.Before && e.Block.Id.EndsWith("_apply")) stop.Cancel();
            })).Results.Single();
            Check(stop.IsCancellationRequested && cancelled.State!=TestRunState.Completed,"cancel after enabling both outputs");
            var reused=Verify((await package.RunAsync(root,[new("B","afterCancel")],timeout.Token)).Results.Single());
            Check(ids.SequenceEqual(reused),"cancelled batch lost communication sessions");
            Check(ResourceIntent.Pending(root).Length==0,"unexpected unresolved holds");
            Console.WriteLine("PASS early handover, cross-batch identity and output readback");
        }
        var events=Directory.GetFiles(Path.Combine(root,".environment"),"*.jsonl").SelectMany(File.ReadLines)
            .Select(line=>System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(line).GetProperty("Action").GetString()!).ToArray();
        Check(events.Count(e=>e=="建立通信会话")==3 && events.Count(e=>e=="关闭通信会话")==3 &&
            events.Count(e=>e.StartsWith("恢复回读已确认 ") && e.EndsWith("=OFF"))==14,"session and shutdown counts");
        using(var next=RunPackage.Open(path).WithStations(profile with { Mode=StationMode.Batch }))
        {
            var runs=(await next.RunAsync(root,[new("A","A2"),new("B","B2")],default)).Results;
            foreach(var run in runs) Check(!Verify(run).Intersect(ids).Any(),"session leaked across environments");
        }
        await BiasSource(root);
        var managed=project with {DeviceRoles=[project.DeviceRoles![0] with {
            Driver=SimulationRuntime.Driver(SimulationRuntime.Source,"C#") },..project.DeviceRoles.Skip(1)]};
        using(var host=RunPackage.Open(RunPackage.Publish(root,managed)).WithStations(profile))
            Verify((await host.RunAsync(root,[new("A","managed")],default)).Results.Single());
        await LegacyBlocks(root);
        var failed=profile with {Schema=2,Mappings=[profile.Mappings[0] with {Connection=new("tcp",Fault:"stuckon")},
            ..profile.Mappings.Skip(1)]};
        var broken=RunPackage.Open(path).WithStations(failed);
        try
        {
            var result=(await broken.RunAsync(root,[new("A","failure")],default)).Results.Single();
            Check(result.State!=TestRunState.Completed && broken.Resources.Single(r=>r.Resource=="PS").State=="已隔离","stuck output passed");
            Reject(()=>broken.RunAsync(root,[new("B","blocked")],default).GetAwaiter().GetResult());
        }
        finally { try {broken.Dispose();} catch(AggregateException) {} }
        Check(ResourceIntent.Pending(root).Single().Resource=="PS","failed handover must persist");
        using(var blocked=RunPackage.Open(path).WithStations(profile))
            Reject(()=>blocked.RunAsync(root,[new("B","blockedAgain")],default).GetAwaiter().GetResult());
        ResourceIntent.Pending(root).Single().Review(root,"simulation reset confirmed");
        using(var recovered=RunPackage.Open(path).WithStations(profile))
            Verify((await recovered.RunAsync(root,[new("B","recovered")],default)).Results.Single());
        Console.WriteLine("PASS failed shutdown quarantines source and blocks next station");
    }

    private static async Task LegacyBlocks(string root)
    {
        var basis=new VisualProject("LegacyBlocks",[]) {FaultStation="",Specs=[new("关断","V",0,0)],
            Devices=[new("src","电源","CH1",SimDriver.Command("电源"),Port:"VIN",Resource:"LegacyPS"),
                new("vm","电压表","CH1",SimDriver.Command("电压表"),Port:"VOUT",Resource:"LegacyVM")]};
        var method=new ItemMethod("Test","分段",[
            new(new("set",BlockKind.Supply,"上电",Value:4,Unit:"V",Device:"src")),
            new(new("read",BlockKind.Read,"读数",Unit:"V",Device:"vm")),
            new(new("judge",BlockKind.Check,"复核",Unit:"V",Spec:"关断",Input:"read"))
        ],[],[],[],[],[],[]).ArrangeDevices("power set set\nmeasure read read");
        var env=TestEnvironment.Empty with {Segmented=true,Resources=[new("src",ResourceLifetime.Item),new("vm",ResourceLifetime.Item)]};
        var project=new TestProgram(env,new("分段",[],[ProgramStep.Call("call","分段","Test")],[],[]),[method]).Apply(basis);
        var run=(await VisualRun.Execute(root,project,[new("A","legacy")],default)).Results.Single();
        Check(run.Verdict==TestVerdict.Pass,"legacy supply setting leaked across device blocks");
    }

    private static async Task BiasSource(string root)
    {
        var requested=DriverPackage.Create(DriverDraft.New(ExampleType("bias-source").Domain).Check(),true);
        var driver=requested.Driver;
        DeviceExtensionStore.Local.Update(c=>c.Install(requested).Enable(driver.Digest,DeviceAudience.Both)
            .GrantLeases(driver.Digest,DeviceAudience.Both));
        Block Step(string id,string method)=>driver.Domain.Primitives.Single(p=>p.Method.Name==method).Block(id,"source");
        var item=new ItemMethod("Test","偏置源交接",[
            new(Step("set","setBias") with {Value=3}),new(Step("on","enable")),new(Step("active","readOutput")),
            new(Step("after","readOutput")),new(Step("bias","readBias")),
            new(new("check",BlockKind.Check,"偏置复位",Input:"bias",Unit:"V",Spec:"初始偏置"))
        ],[],[],[],[],[],[]).ArrangeDevices("drive set active\ncheckOff after bias");
        var env=TestEnvironment.Empty with {Segmented=true,Resources=[new("source",ResourceLifetime.Item)]};
        var basis=new VisualProject("Bias",[]) {FaultStation="",Specs=[new("初始偏置","V",0,0)],
            DeviceRoles=[new("source",driver,new("uart"))]};
        var program=new TestProgram(env,new("偏置复核",[],[ProgramStep.Call("test","检查","Test")],[],[]),[item]);
        Reject(()=>(program with {Environment=env with {Resources=[new("source",ResourceLifetime.Operation)]}}).Apply(basis));
        var path=RunPackage.Publish(root,program.Apply(basis));
        var profile=new StationProfile(["A","B"],StationMode.Batch,2,[
            new("source","BIAS",InstrumentAccess.Exclusive,1,new(){["A"]=1,["B"]=1})]);
        using var package=RunPackage.Open(path).WithStations(profile);
        var runs=(await package.RunAsync(root,[new("A","bias1"),new("B","bias2")],default)).Results;
        foreach(var run in runs)
        {
            var state=run.Steps.Where(s=>s.Outputs.GetValueOrDefault("method")?.Text=="readOutput")
                .Select(s=>s.Outputs["deviceReading"].Fields["enabled"].Boolean);
            Check(run.Verdict==TestVerdict.Pass && state.SequenceEqual([true,false]),"UART handover "+string.Join(",",run.Errors));
        }
        Console.WriteLine("PASS generated UART bias source, automatic disable and register readback");
    }
}
