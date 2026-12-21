using Ate;
using Ate.Components;
using Ate.Devices;
using Ate.DeviceSdk;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static class ExtensionProgramChecks
{
    static void Check(bool ok,string text)
    {
        if(!ok) throw new Exception(text);
        Console.WriteLine("PASS "+text);
    }

    static void Reject(Action action,string text)
    {
        try { action(); }
        catch(InvalidDataException) { Check(true,text); return; }
        throw new Exception("accepted "+text);
    }

    public static async Task Run(string root)
    {
        var p=ProgramExamples.DcModule();
        var source=p.Program!;
        var library=p.ExportMethod("Voltage","test.power",1);
        string file=Path.Combine(root,"power.atelib");
        library.Save(file);
        var program=source with {Items=[],Flow=source.Flow with {Main=[]}};
        var project=program.Apply(p with {Name="Imported"}).Reference(ComponentLibrary.Read(file)).UseMethod(library.Id,"Voltage");
        var linked=project.Program! with {Flow=source.Flow};
        var other=linked.DuplicateEntry("快速测试");
        var main=other.Items.Single().Series("scan","扫描",[new(){["current"]="0.1"},new(){["current"]="1"}]);
        other=other with {Flow=other.Flow with {Main=main}};
        var entry=other.SelectEntry(source.Flow.Title).Apply(project);
        Reject(()=>entry.RemoveLibrary(library.Id),"reject removal of linked methods");
        Reject(()=>(linked with {Items=[linked.Items[0] with {Title="changed"}]}).Apply(project),"reject modified definition");
        var path=RunPackage.Publish(root,entry);
        var upgrade=library with {Version=2,Methods=[library.Methods![0] with {Version=2,Title="新测量"}]};
        Check(entry.Review(upgrade).Affected.Length>=5,"all flow dependencies");
        var upgraded=entry.ReplaceLibraries(upgrade);
        Check(upgraded.Program!.Flow.Main[0].Revision==2 && upgraded.Program.OtherFlows![0].Main[1].Revision==2,"upgrade entry revisions");
        File.Delete(file);
        var station=new StationProfile(["A"],StationMode.Independent,1,[]);
        using(var original=RunPackage.Open(path).WithStations(station))
        {
            Check(original.FormatName=="ATE.NET/Visual/8" && original.Visual!.Program!.Items[0].Version==1,"frozen method library");
            var run=(await original.RunAsync(root,[new("A","one")],default)).Results.Single();
            Check(run.Verdict==TestVerdict.Pass && run.EvidenceComplete,"execute without library on disk");
        }
        var repeated=other with {Flow=other.Flow with {Main=[..main,new(new("again",BlockKind.Call,"复测",Input:"scan"))]}};
        using(var again=RunPackage.Open(RunPackage.Publish(root,repeated.Apply(project))).WithStations(station))
        {
            var run=(await again.RunAsync(root,[new("A","repeat")],default)).Results.Single();
            Check(run.Verdict==TestVerdict.Pass && run.Steps.Count(s=>s.Outputs.GetValueOrDefault("label")?.Text=="输出电压")==4,
                "repeat a grouped series with new invocations");
        }
        var series=other.Apply(project);
        using(var quick=RunPackage.Open(RunPackage.Publish(root,series)).WithStations(station))
        {
            var run=(await quick.RunAsync(root,[new("A","two")],default)).Results.Single();
            Check(run.Verdict==TestVerdict.Pass && run.Steps.Count(s=>s.Outputs.GetValueOrDefault("label")?.Text=="输出电压")==2,"execute selected parameter series");
        }
        var domain=library with {Blueprint=new(source.Environment,source.Flow,p.Devices,p.Specs)};
        var generated=ProgramBlueprint.Create("Generated",domain);
        Check(ProgramCapabilities.Inspect(generated).Any(c=>c.Kind=="测试项" && c.Description==library.Id),"domain template loads locked method");
        await Tools(root,p);
        await Services(root,path,station);
        await Mixed(root,p);
        await Meters(root);
        await LeaseDeclarations(root);
    }

    private sealed class Observer(List<string> log,string name) : IEnvironmentService
    {
        public void Fault(string? resource,string reason)=>log.Add(name+" fault");
        public void Dispose()=>log.Add(name+" close");
    }

    private sealed class Sink : IResultDestination
    {
        public string Identity=>"test.order.v1";
        internal List<string> Keys=[];
        public Task AcceptAsync(string key,ArchivedRun result,CancellationToken token)
        {
            Keys.Add(key);
            if(Keys.Count==1) throw new IOException("lost receipt");
            return Task.CompletedTask;
        }
    }

    static async Task Services(string root,string path,StationProfile station)
    {
        var log=new List<string>();
        using var original=RunPackage.Open(path);
        using(var broken=original.WithEnvironmentServices(c=>new Observer(log,"x"),c=>throw new InvalidDataException("init")).WithStations(station))
        {
            try { await broken.RunAsync(root,[new("A","init")],default); throw new Exception("bad initialization"); }
            catch(InvalidDataException e) when(e.Message=="init") {}
        }
        Check(log.SequenceEqual(["x fault","x close"]),"failed environment startup releases opened services");
        log.Clear();
        RunKey key;
        using(var bound=original.WithEnvironmentServices(c=>{log.Add(c.Entry);return new Observer(log,"a");},
            c=>new Observer(log,"b")).WithStations(station))
        {
            var batch=await bound.RunAsync(root,[new("A","A1")],default);
            await bound.RunAsync(root,[new("A","A2")],default);
            key=new(batch.Id,batch.Results.Single().StationRunId);
        }
        Check(log.SequenceEqual(["出厂测试","b close","a close"]),"one service scope across batches, reverse disposal");
        var receiver=new Sink();
        var deliver=new ResultDelivery(root);
        try { await deliver.SendAsync(key,receiver); throw new Exception("missing failure"); } catch(IOException) {}
        var receipt=await deliver.SendAsync(key,receiver);
        var again=await deliver.SendAsync(key,receiver);
        Check(receipt==again && receiver.Keys.Count==2 && receiver.Keys.Distinct().Count()==1,"retry delivery by original key without executing again");
        var directory=Path.Combine(root,"export");
        var file=await deliver.SendAsync(key,new JsonDestination(directory));
        Check(File.ReadAllText(Path.Combine(directory,file.Key+".json")).Contains(key.Run.ToString()),"export verified JSON");
    }

    static async Task Tools(string root,VisualProject p)
    {
        var tool=ComponentAuthor.Extract(VisualExamples.LoadSweep(),["test"],"bench.meter",1,"voltage","电压检查");
        var project=p.Reference(tool.Library);
        var program=project.Program!;
        var item=program.Items.Single();
        var call=ComponentAuthor.Instance(project,tool.Library.Id,"voltage","verify",bindings:[new("input1","mean")]);
        item=item with { Body=[..item.Body,new(call),new(new("capture",BlockKind.Capture,"波形",Value:2,Unit:"V"))],
            Inputs=[..item.Inputs,new("points","array",Initial:"[1,2,3]"),new("limits","record",Initial:"{\"max\":5}")],
            Outputs=[..item.Outputs,new("trace","artifact",Initial:"N.capture"),new("curve","array",Initial:"I.points"),new("sample",Initial:"I.limits.max + I.points.at1")] };
        var flow=program.Flow with {Main=[..program.Flow.Main,
            new(new("total",BlockKind.Constant,"求和"),"R.full.sample + R.light.curve.at0"),
            new(new("checked",BlockKind.Check,"结果",Input:"total",Low:8,High:8))]};
        var environment=program.Environment with {
            Globals=[..program.Environment.Globals,new("settings","record",Initial:"{\"high\":6}"),
                new("limit",Initial:"G.settings.high")],
            Constraints=[..program.Environment.Constraints,new("结构化环境变量","G.settings.high == G.limit")] };
        var built=(program with {Items=[item],Flow=flow,Environment=environment}).Apply(project);
        using var package=RunPackage.Open(RunPackage.Publish(root,built)).WithStations(new(["A"],StationMode.Independent,1,[]));
        var result=(await package.RunAsync(root,[new("A","tools")],default)).Results.Single();
        var trace=result.Steps.First(s=>s.Outputs.ContainsKey("wave")).Outputs["wave"].Text!;
        Check(result.Steps.Any(s=>s.Outputs.GetValueOrDefault("program")?.Text?.Contains("R.light.trace = "+trace)==true),
            "method returns archived waveform by reference");
        Check(result.Verdict==TestVerdict.Pass && result.Steps.Any(s=>s.Outputs.ContainsKey("library")),
            "component in method and structured parameter projection "+string.Join(" / ",result.Errors));
    }

    static async Task Mixed(string root,VisualProject p)
    {
        var source=p.Program!;
        var env=source.Environment with {Segmented=true};
        var mixed=(source with {Environment=env}).Apply(p);
        var profile=new StationProfile(["A","B"],StationMode.Independent,2,
            [new("meter","VM",InstrumentAccess.Exclusive,1,new(){["A"]=1,["B"]=1})]);
        using var package=RunPackage.Open(RunPackage.Publish(root,mixed)).WithStations(profile);
        var busy=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var a=Task.Run(()=>package.RunAsync(root,[new("A","M1")],timeout.Token,reading:e=>{
            if(e.Before && e.Block.Id=="full") { busy.TrySetResult(); resume.Task.Wait(timeout.Token); }
        }));
        try
        {
            await busy.Task.WaitAsync(timeout.Token);
            Check(package.Resources.Single(r=>r.Resource=="VM").Users.Length==0 &&
                package.Resources.Single(r=>r.Resource=="PS").Users is ["A"],"mixed routing does not promote the meter");
            var b=await package.RunAsync(root,[new("B","M2")],timeout.Token);
            Check(b.Results.Single().Verdict==TestVerdict.Pass &&
                package.Resources.Single(r=>r.Resource=="PS") is {Users:["A"],Value:5},"station B leaves shared supply on");
        }
        finally { resume.TrySetResult(); await a; }
    }

    static async Task LeaseDeclarations(string root)
    {
        var grant=new DeviceLeaseCapabilities(DeviceLeaseScope.Item,["measureVoltage"]);
        grant.Validate();
        Reject(()=>(grant with {Scopes=(DeviceLeaseScope)8}).Validate(),"unknown scope");
        Reject(()=>(grant with {IndependentChannels=1}).Validate(),"invalid channel count");
        Reject(()=>(grant with {PassiveReads=["read","read"]}).Validate(),"duplicate method");
        var subset=SimulationRuntime.Meter with {ApproveLeases=(_,_)=>grant};
        var driver=SimulationRuntime.Driver(SimulationRuntime.Meter,"JavaScript");
        Reject(()=>subset.RequireLease(driver,new("tcp"),ResourceLifetime.Operation,[]),"item-only driver cannot borrow per operation");
        Reject(()=>subset.RequireLease(driver,new("tcp"),ResourceLifetime.Item,[subset.Primitives[1].Block("read","dmm")]),
            "unlisted device method denied");
        var source=SimulationRuntime.Source with {ApproveLeases=(_,_)=>grant};
        Reject(()=>source.Leases(SimulationRuntime.Driver(SimulationRuntime.Source,"JavaScript"),new("tcp")),
            "protected output driver cannot declare passive handover");
        var profile=StationProfile.Read("examples/stations/sensors-2.atestations");
        foreach(var scope in new[]{ResourceLifetime.Item,ResourceLifetime.Operation})
        {
            var project=ModuleExample.Sensors(scope);
            var capabilities=ProgramCapabilities.Inspect(project).Where(c=>c.Kind=="占用能力").ToArray();
            Check(capabilities.Length==2 && capabilities.Single(c=>c.Identity=="probe").Description.Contains("仅整机") &&
                capabilities.Single(c=>c.Identity=="dmm").Description.Contains("2 个独立通道"),"host capability diagnostics");
            Reject(()=>StationPlan.For(project,profile with {Mappings=[profile.Mappings[1] with {Role="probe",Resource="RTU"}]}),
                "exclusive probe rejects channel sharing");
            Reject(()=>StationPlan.For(project,profile with {Mappings=[profile.Mappings[1] with {Capacity=3}]}),
                "capacity beyond driver grant");
            var probe=project.DeviceRoles![0];
            var changed=probe.Driver with {Source=probe.Driver.Source+"\n// changed"};
            Reject(()=>project.Program!.Apply(project with {DeviceRoles=[probe with {Driver=changed.Seal()},project.DeviceRoles[1]]}),
                "modified and resealed driver loses grant");
            var path=RunPackage.Publish(root,project);
            using var package=RunPackage.Open(path).WithStations(profile);
            var batch=await package.RunAsync(root,[new("A","TA"),new("B","TB")],default);
            Check(batch.Results.Count==2 && batch.Results.All(r=>r.State==TestRunState.Completed && r.Verdict==TestVerdict.Pass &&
                r.Steps.Single(s=>s.Outputs.GetValueOrDefault("method")?.Text=="readTemperature")
                    .Outputs["deviceReading"].Fields["temperature"].Number==23.5) &&
                package.Resources.All(r=>r.State=="可用") && ResourceIntent.Pending(root).Length==0,
                scope+" shares UART probe alongside independent TCP meter channels");
        }
        var published=RunPackage.Publish(root,ModuleExample.Sensors(ResourceLifetime.Operation));
        foreach(var (role,resource,fault,transport) in new[]{
            ("probe","RTU","crc","uart"),("dmm","DMM","malformed","tcp")})
        {
            var wiring=profile with {Mode=StationMode.Independent,Schema=2,Mappings=profile.Mappings.Select(m=>m.Role==role
                ? m with {Connection=new(transport,Fault:fault)} : m).ToArray()};
            var package=RunPackage.Open(published).WithStations(wiring);
            bool shutdownFailed=false;
            try
            {
                var run=(await package.RunAsync(root,[new("A","fault-"+role)],default)).Results.Single();
                Check(run.State!=TestRunState.Completed && package.Resources.All(r=>
                    r.State==(r.Resource.StartsWith(resource,StringComparison.Ordinal)?"已隔离":"可用")),
                    fault+" isolates only the affected parent including sibling channels: "+
                    string.Join(",",package.Resources.Select(r=>r.Resource+"="+r.State)));
                bool blocked=false;
                try { await package.RunAsync(root,[new("B","blocked-"+role)],default); }
                catch(InvalidOperationException e) when(e.Message.Contains("已隔离")) { blocked=true; }
                Check(blocked,"other station cannot reconnect before review");
            }
            finally
            {
                try { package.Dispose(); }
                catch(AggregateException) { shutdownFailed=true; }
            }
            var pending=ResourceIntent.Pending(root);
            Check(shutdownFailed && pending.Length==1 && pending[0].Resource==resource,"persist unresolved device handover");
            pending[0].Review(root,"simulated transport reset after injected failure");
        }
    }

    static async Task Meters(string root)
    {
        var domain=SimulationRuntime.Meter;
        var driver=SimulationRuntime.Driver(domain,"JavaScript");
        var basis=new VisualProject("MeterSharing",[]) {DeviceRoles=[new("dmm",driver,new("uart"))]};
        var method=new ItemMethod("Read","读取",[new(domain.Primitives[0].Block("read","dmm")),new(new("report",BlockKind.Report,"数值",Input:"read",Unit:"V"))],
            [],[new("v",Unit:"V",Initial:"N.read")],[],[],[],[]);
        var env=TestEnvironment.Empty with {Segmented=true,Resources=[new("dmm",ResourceLifetime.Item)]};
        var program=new TestProgram(env,new("测量",[],[ProgramStep.Call("test","test","Read"),
            new(new("after",BlockKind.Note,"end"))],[],[]),[method]);
        Reject(()=>(program with {Environment=env with {Segmented=false}}).Apply(basis),"legacy driver restrictions");
        Reject(()=>program.Apply(basis with {DeviceRoles=[new("dmm",SimulationRuntime.Driver(domain,"JavaScript",id:"other"),new("uart"))]}),"unapproved meter implementation");
        var p=program.Apply(basis);
        var profile=new StationProfile(["A","B"],StationMode.Independent,2,
            [new("dmm","DMM",InstrumentAccess.Exclusive,1,new(){["A"]=1,["B"]=1})]);
        var path=RunPackage.Publish(root,p);
        var channels=profile with {Mode=StationMode.Batch,Mappings=[new("dmm","DMM",InstrumentAccess.Channels,2,new(){["A"]=1,["B"]=2})]};
        using(var grouped=RunPackage.Open(path).WithStations(channels))
        {
            var runs=(await grouped.RunAsync(root,[new("A","C1"),new("B","C2")],default)).Results;
            Check(runs.All(r=>r.State==TestRunState.Completed) &&
                runs.Select(r=>r.Steps.Single(s=>s.Outputs.ContainsKey("deviceReading")).Outputs["channel"].Text)
                    .ToHashSet().SetEquals(["CH1","CH2"]),"separate simulated channels with per-reading evidence");
        }
        using var package=RunPackage.Open(path).WithStations(profile);
        var reached=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var next=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var first=Task.Run(()=>package.RunAsync(root,[new("A","A1")],timeout.Token,reading:e=>{
            if(e.Before && e.Block.Id=="after") { reached.TrySetResult(); next.Task.Wait(timeout.Token); }
        }));
        try
        {
            if(await Task.WhenAny(first,reached.Task)==first) throw new Exception(string.Join(",",(await first).Results[0].Errors));
            Check(package.Resources.Single().Users.Length==0,"item releases before station finishes");
            var second=await package.RunAsync(root,[new("B","B1")],timeout.Token);
            Check(second.Results.Single().State==TestRunState.Completed,"second station measures before first finishes");
        }
        finally { next.TrySetResult(); await first; }

        var busy=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var owner=Task.Run(()=>package.RunAsync(root,[new("A","A2")],timeout.Token,reading:e=>{
            if(e.Before && e.Block.Id.EndsWith("_read")) { busy.TrySetResult(); release.Task.Wait(timeout.Token); }
        }));
        try
        {
            await busy.Task.WaitAsync(timeout.Token);
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            var pending=package.RunAsync(root,[new("B","B2")],stop.Token);
            while(!package.Resources.Single().Waiting.Contains("B"))
                await Task.Delay(10,timeout.Token);
            stop.Cancel();
            try { await pending; } catch(OperationCanceledException) {}
            Check(package.Resources.Single() is { Users:["A"],Waiting:[] },"cancelled waiter cannot release the active meter");
        }
        finally { release.TrySetResult(); await owner; }
    }
}
