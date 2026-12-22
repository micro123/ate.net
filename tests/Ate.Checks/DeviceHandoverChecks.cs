using System.Text.Json;
using Ate;
using Ate.Components;
using Ate.Devices;
using Ate.Extensions;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class StationChecks
{
    private static VisualProject RangeProject(DeviceDriver driver, ResourceLifetime scope = ResourceLifetime.Item)
    {
        var basis = new VisualProject("RangeCheck", [])
        {
            FaultStation = "",
            Specs = [new("初始量程", "V", 9.9, 10.1), new("测量电压","V",2.4,2.6)],
            DeviceRoles = [new("box", driver, new("uart"))]
        };
        Block Step(string id, string name) => driver.Domain.Primitives.Single(p=>p.Method.Name==name).Block(id,"box");
        var item = new ItemMethod("Measure","电压采集",[
            new(Step("initial","readRange")),
            new(new("before",BlockKind.Check,"检查量程",Input:"initial",Unit:"V",Spec:"初始量程")),
            new(Step("configure","setRange") with { Value=3 }),
            new(Step("changed","readRange")),
            new(Step("voltage","readVoltage")),
            new(new("judge",BlockKind.Check,"检查电压",Input:"voltage",Unit:"V",Spec:"测量电压"))
        ],[],[new("v",Unit:"V",Initial:"N.voltage")],[],[],[],[]);
        var env = TestEnvironment.Empty with { Segmented=true, Resources=[new("box",scope)] };
        return new TestProgram(env, new("复测",[],[ProgramStep.Call("one","首次","Measure"),
            ProgramStep.Call("two","再次","Measure")],[],[]),[item]).Apply(basis);
    }

    internal static async Task DeviceHandover(string root)
    {
        Directory.CreateDirectory(root);
        var store = DeviceExtensionStore.Local;
        var draft = DriverDraft.New(ExampleType("range-meter").Domain);
        var ordinary = DriverPackage.Create(draft.Check());
        var file = Path.Combine(root,"range.ateext");
        Check(DeviceCommands.Run(["pack-leases","examples/devices/range-meter.atedevice",draft.Id,draft.Release,file])==0,"pack");
        var requested = DriverPackage.Read(file);
        var driver = requested.Driver;
        string digest = driver.Digest;
        Check(requested.Format=="ATE.NET/DeviceExtension/4" && driver.RequestLeases &&
            digest!=ordinary.Driver.Digest, "request must affect the digest");
        Reject(()=>DriverPackage.Create(DriverDraft.New(ExampleType("fy3900").Domain).Check(),true));
        Reject(()=>DriverPackage.Create((driver with { Source=driver.Source+"\n// edits" }).Seal(),true));
        var spec = ExampleType("range-meter");
        var missing = spec with { Actions=spec.Actions.Where(x=>x.Name!="readRange").ToArray() };
        Reject(()=>DriverPackage.Create(DriverDraft.New(missing.Domain).Check(),true));
        var passive = DriverPackage.Create(DriverDraft.New(ExampleType("lamp").Domain).Check(),true).Driver;
        Check(passive.Domain.Leases(passive,new("uart")) is { Restore.Length:0 } passiveGrant &&
            passiveGrant.Supports(Ate.DeviceSdk.DeviceLeaseScope.Operation), "read-only line approval");
        var project = RangeProject(driver);
        Reject(()=>RangeProject(driver,ResourceLifetime.Operation));
        var profile = new StationProfile(["A","B"],StationMode.Batch,2,[
            new("box","UART",InstrumentAccess.Exclusive,1,new(){["A"]=1,["B"]=1})]);
        var path = RunPackage.Publish(root,project);
        var installed = store.Update(c=>c.Install(requested));
        Reject(()=>installed.GrantLeases(digest,DeviceAudience.Studio));
        Reject(()=>installed.Install(ordinary));
        var studio = store.Update(c=>c.Enable(digest,DeviceAudience.Studio));
        Reject(()=>studio.GrantLeases(digest,DeviceAudience.Both));
        Reject(()=>DeviceExecution.Prepare(project,StationPlan.For(project,profile),[new("A","test")]));
        Check(ProgramCapabilities.Inspect(project).Any(c=>!c.Available && c.Description.Contains("分时")),"missing local lease grant");
        var both = store.Update(c=>c.Enable(digest,DeviceAudience.Both).GrantLeases(digest,DeviceAudience.Studio));
        Reject(()=>both.Authorize(driver,DeviceAudience.Runner,true));
        both.Authorize(driver,DeviceAudience.Runner);
        both.Authorize(driver,DeviceAudience.Studio,true);
        var upgraded = DriverPackage.Create((draft with { Release="1.1.0" }).Check(),true);
        var current = store.Update(c=>c.Install(upgraded).Enable(upgraded.Driver.Digest,DeviceAudience.Both));
        Reject(()=>current.Authorize(driver,DeviceAudience.Studio,true));
        Reject(()=>current.Authorize(upgraded.Driver,DeviceAudience.Studio,true));
        var rollback = store.Update(c=>c.Rollback(upgraded.Driver.Digest));
        rollback.Authorize(driver,DeviceAudience.Studio,true);
        Reject(()=>rollback.Disable(digest).Enable(digest,DeviceAudience.Both).Authorize(driver,DeviceAudience.Studio,true));
        store.Update(c=>c.GrantLeases(digest,DeviceAudience.Both));
        Console.WriteLine("PASS requested scope, exact driver, separate audience, version upgrade, rollback and revocation");

        static void Verify(TestRunResult run)
        {
            var ranges = run.Steps.Where(s=>s.Outputs.GetValueOrDefault("method")?.Text=="readRange")
                .Select(s=>s.Outputs["deviceReading"].Fields["range"].Number);
            Check(run.Verdict==TestVerdict.Pass && run.State==TestRunState.Completed &&
                ranges.SequenceEqual([10d,3d,10d,3d]), "missing verified handover "+string.Join(",",run.Errors));
        }
        var data = Path.Combine(root,"batch");
        using (var package=RunPackage.Open(path).WithStations(profile))
        {
            var batch=await package.RunAsync(data,[new("A","A1"),new("B","B1")],default);
            foreach (var run in batch.Results) Verify(run);
            Check(package.Resources.Single().State=="可用" && ResourceIntent.Pending(data).Length==0,"lease not retired");
            store.Update(c=>c.GrantLeases(digest,DeviceAudience.None));
            Reject(()=>package.RunAsync(data,[new("A","A2"),new("B","B2")],default).GetAwaiter().GetResult());
            store.Update(c=>c.GrantLeases(digest,DeviceAudience.Both));
        }
        var events=Directory.GetFiles(Path.Combine(data,".environment"),"*.jsonl").SelectMany(File.ReadLines)
            .Select(line=>JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        Check(events.Count(e=>e.GetProperty("Action").GetString()=="恢复回读已确认 readRange=10")==4,"restoration evidence");
        foreach (var host in new[]{"Ate.Runner","Ate.Runner.Headless"})
        {
            var results=await DeviceRunner(host,path,profile,Path.Combine(root,host));
            Check(results.Length==2,host);
            foreach(var result in results) Verify(result.Run);
        }
        Console.WriteLine("PASS two stations, two calls per station and both Runner hosts restore 3 V to 10 V");

        var cancelledData=Path.Combine(root,"cancelled");
        using (var package=RunPackage.Open(path).WithStations(profile with { Mode=StationMode.Independent }))
        using (var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        using (var stop=CancellationTokenSource.CreateLinkedTokenSource(timeout.Token))
        {
            var written=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var owner=Task.Run(()=>package.RunAsync(cancelledData,[new("A","cancel")],stop.Token,reading:e=>
            {
                if (!e.Before && e.Block.Id.EndsWith("_configure",StringComparison.Ordinal))
                {
                    written.TrySetResult();
                    resume.Task.Wait(timeout.Token);
                }
            }));
            try
            {
                await written.Task.WaitAsync(timeout.Token);
                var waiter=package.RunAsync(cancelledData,[new("B","next")],timeout.Token);
                while(!package.Resources.Single().Waiting.Contains("B")) await Task.Delay(10,timeout.Token);
                stop.Cancel();
                resume.TrySetResult();
                try
                {
                    var cancelled=await owner;
                    Check(cancelled.Results.Single().State!=TestRunState.Completed,"cancel should stop owner");
                }
                catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
                Verify((await waiter).Results.Single());
            }
            finally { resume.TrySetResult(); }
            Check(ResourceIntent.Pending(cancelledData).Length==0,"cancelled handover remains unresolved");
        }
        var history=Directory.GetFiles(Path.Combine(cancelledData,".environment"),"*.jsonl").SelectMany(File.ReadLines)
            .Select(line=>JsonSerializer.Deserialize<JsonElement>(line))
            .Select(e=>(Station:e.GetProperty("Station").GetString(),Action:e.GetProperty("Action").GetString()!)).ToList();
        int verified=history.FindIndex(e=>e.Station=="A" && e.Action=="恢复回读已确认 readRange=10");
        Check(verified>=0 && verified<history.FindIndex(e=>e.Station=="B" && e.Action.StartsWith("取得 ")),
            "next holder must wait for readback after cancellation");
        Console.WriteLine("PASS cancellation after write restores with independent token before granting next station");

        var wiring=profile with { Mode=StationMode.Independent,Schema=2,
            Mappings=[profile.Mappings[0] with { Connection=new("uart",Fault:"restore") }] };
        var broken=RunPackage.Open(path).WithStations(wiring);
        bool failed=false;
        try
        {
            var result=(await broken.RunAsync(data,[new("A","fault")],default)).Results.Single();
            Check(result.State!=TestRunState.Completed && result.Verdict!=TestVerdict.Pass &&
                result.Steps.All(s=>s.Outputs.GetValueOrDefault("program")?.Text?.Contains("R.one.v")!=true),
                "failed readback must suppress item outputs and success");
            Check(broken.Resources.Single().State=="已隔离","device handed over after failed readback");
            Reject(()=>broken.RunAsync(data,[new("B","blocked")],default).GetAwaiter().GetResult());
        }
        finally
        {
            try { broken.Dispose(); }
            catch(AggregateException) { failed=true; }
        }
        Check(failed && ResourceIntent.Pending(data).Single().Resource=="UART","hold must survive failed handover");
        var clean=profile with { Mode=StationMode.Independent };
        using (var reopened=RunPackage.Open(path).WithStations(clean))
            Reject(()=>reopened.RunAsync(data,[new("B","still-blocked")],default).GetAwaiter().GetResult());
        ResourceIntent.Pending(data).Single().Review(data,"simulation reset confirmed");
        using (var recovered=RunPackage.Open(path).WithStations(clean))
            Verify((await recovered.RunAsync(data,[new("B","recovered")],default)).Results.Single());
        Check(ResourceIntent.Pending(data).Length==0,"verified recovery should retire prior hold");
        Console.WriteLine("PASS ignored restore write detected by transport readback, item output rejected and next station blocked");

        store.Update(c=>c.Install(DriverPackage.Create(passive)).Enable(passive.Digest,DeviceAudience.Both)
            .GrantLeases(passive.Digest,DeviceAudience.Both));
        var lamp=new VisualProject("PassiveLamp",[]) { DeviceRoles=[new("box",passive,new("uart"))],
            Specs=[new("频率","Hz",2,3)], FaultStation="" };
        var environment=TestEnvironment.Empty with { Segmented=true, Resources=[new("box",ResourceLifetime.Operation)] };
        var flow=new ProductFlow("闪烁频率",[],[
            new(passive.Domain.Primitives.Single().Block("flash","box")),
            new(new("check",BlockKind.Check,"频率",Input:"flash",Unit:"Hz",Spec:"频率"))],[],[]);
        var lampPath=RunPackage.Publish(root,new TestProgram(environment,flow,[]).Apply(lamp));
        using var lampRun=RunPackage.Open(lampPath).WithStations(profile);
        var readings=await lampRun.RunAsync(data,[new("A","L1"),new("B","L2")],default);
        Check(readings.Results.Count==2 && readings.Results.All(r=>r.State==TestRunState.Completed && r.Verdict==TestVerdict.Pass) &&
            ResourceIntent.Pending(data).Length==0,"passive per-operation access");
        Console.WriteLine("PASS recovery after review and third-party passive sensor per-operation access");
    }
}
