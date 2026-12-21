using Ate;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static class ProgramModelChecks
{
    private static void Check(bool condition,string label)
    {
        if(!condition) throw new Exception(label);
    }
    private static void Rejected(Action act)
    {
        try { act(); }
        catch(Exception e) when(e is InvalidDataException or InvalidOperationException or AggregateException) { return; }
        throw new Exception("invalid program accepted");
    }
    internal static async Task Run(string root)
    {
        var p=ProgramExamples.DcModule();
        var program=p.Program!;
        var env=program.Environment;
        var flow=program.Flow;
        var item=program.Items.Single();
        var profile=new StationProfile(["A","B"],StationMode.Independent,2,[]);
        var dir=Path.Combine(root,"program");
        string Evidence(TestRunResult r)=>string.Join("\n",r.Steps.Select(s=>s.Outputs.GetValueOrDefault("program")?.Text));
        void Healthy(TestRunResult r)
        {
            Check(r.State==TestRunState.Completed && r.EvidenceComplete && r.Verdict==TestVerdict.Pass,
                r.State+" "+r.Verdict+" "+string.Join("\n",r.Errors));
            Check(r.Steps.Count(s=>s.Outputs.GetValueOrDefault("label")?.Text=="输出电压")==2,"two calls");
            Check(!r.Steps.Any(s=>s.Outputs.GetValueOrDefault("node")?.Text=="fault"),"unexpected fault");
        }
        var path=RunPackage.Publish(dir,p);
        using(var original=RunPackage.Open(path))
        {
            Check(original.FormatName=="ATE.NET/Visual/7" && original.Resources.Length==0,"reader");
            using var bound=original.WithStations(profile);
            var arrived=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var a=Task.Run(()=>bound.RunAsync(dir,[new("A","A1")],deadline.Token,reading:e=>{
                if(e.Before && e.Block.Id=="light") { arrived.TrySetResult(); release.Task.Wait(deadline.Token); }
            }));
            try
            {
                var first=await Task.WhenAny(a,arrived.Task).WaitAsync(deadline.Token);
                if(first==a) throw new Exception(string.Join(" / ",(await a).Results[0].Errors));
                var b=await bound.RunAsync(dir,[new("B","B1")],deadline.Token);
                Healthy(b.Results.Single());
                Check(bound.Resources.Single(s=>s.Resource=="PS") is {Users:["A"],Value:5},"B must not close A");
                var b2=await bound.RunAsync(dir,[new("B","B2")],deadline.Token);
                var changes=Evidence(b2.Results.Single());
                Check(changes.Contains("G.count 3 → 4")&&changes.Contains("S.maximum 0 →")&&changes.Contains("L.total 0 →"),changes);
                Check((await new RunArchive(dir).ReadAsync(new(b.Id,b.Results.Single().StationRunId))).IntegrityVerified,"archive");
                Rejected(()=>new Ate.Scripts.BenchReservation(bound.Stations,[new("B","X")]).Dispose());
            }
            finally { release.TrySetResult(); await a; }
            var complete=(await a).Results.Single();
            Healthy(complete);
            Check(Evidence(complete).Contains("G.count 5 → 6"),Evidence(complete));
            Check(bound.Resources.All(r=>r.State=="可用"&&r.Value==0),"retire");
            Check(ResourceIntent.Pending(dir).Length==0,"retired intents");
        }
        using(var batch=RunPackage.Open(path).WithStations(profile with { Mode=StationMode.Batch }))
        {
            var results=await batch.RunAsync(dir,[new("A","A3"),new("B","B3")],default);
            foreach(var r in results.Results) Healthy(r);
            Check(results.Results.Any(r=>Evidence(r).Contains("G.count 3 → 4")),"batch global count");
        }
        VisualProject Alter(ItemMethod it)=>(program with { Items=[it] }).Apply(p);
        Rejected(()=>Alter(item with { Writes=["G.rated"] }));
        Rejected(()=>Alter(item with { Writes=["S.serial"] }));
        Rejected(()=>Alter(item with { Body=[..item.Body,new(new("x",BlockKind.Note,"oops"),"2","I.current")] }));
        Rejected(()=>Alter(item with { Body=[..item.Body,new(new("x",BlockKind.Note,"oops"),"2","S.maximum")] }));
        Rejected(()=>Alter(item with { Inputs=[item.Inputs[0] with {Initial=""}] }));
        Rejected(()=>Alter(item with { Outputs=[new("v",Unit:"A",Initial:"N.mean")] }));
        Rejected(()=>StationPlan.For(Alter(item with {Body=[..item.Body[..^1],item.Body[^1] with {Update=ValueUpdate.Set}]}),profile));
        Rejected(()=>(p with { Blocks=p.Blocks[..^1] }).Validate());
        var single=profile with {Stations=["A"],MaxParallel=1};
        var fault=Alter(item with {Reads=["G.count"],Body=[..item.Body[..^1],new(new("faulty",BlockKind.Constant,"fail"),"1 / G.count")]});
        var failed=(await VisualRun.Execute(dir,fault,[new("A","FAIL")],default,stationsPlan:StationPlan.For(fault,single))).Results.Single();
        Check(failed.State==TestRunState.Error && failed.Steps.Any(s=>s.Outputs.GetValueOrDefault("node")?.Text=="fault") &&
            !Evidence(failed).Contains("R.light.voltage"),string.Join(" ",failed.Errors));
        Rejected(()=>Alter(item with {Inputs=[item.Inputs.Single() with {Access=ValueAccess.Constant}]}));
        Rejected(()=> (program with { Flow=flow with { Main=[..flow.Main,
            new(new("leak",BlockKind.Constant,"leak",Unit:"V"),"N.power")] } }).Apply(p));
        async Task<TestRunResult> RunOne(VisualProject sample)
            => (await VisualRun.Execute(dir,sample,[new("A","ONE")],default,stationsPlan:StationPlan.For(sample,single))).Results.Single();
        var zero=flow.Main[0] with { Arguments=new(){["current"]="0"}, Results=new(){["voltage"]="S.maximum"} };
        var sample=(program with { Flow=flow with {Main=[zero,..flow.Main[1..]]} }).Apply(p);
        var result=await RunOne(sample);
        Healthy(result);
        Check(Evidence(result).Contains("I.current = 0 ·"),"zero override");
        Check(Evidence(result).Contains("S.maximum 0 → 5"),"typed return binding");
        var limit=(program with { Flow=flow with {Main=[zero with {StopOnFail=true},..flow.Main[1..]]} })
            .Apply(p with { Specs=[new("输出电压","V",6,7)]});
        var exceeded=await RunOne(limit);
        Check(exceeded.Verdict==TestVerdict.Fail && exceeded.State==TestRunState.Completed &&
            Evidence(exceeded).Contains("R.light.voltage") && !Evidence(exceeded).Contains("R.full.voltage") &&
            !exceeded.Steps.Any(s=>s.Outputs.GetValueOrDefault("node")?.Text=="fault"),"limit is not a program error");
        var setupFailure=(program with { Flow=flow with { Setup=[new(new("failSetup",BlockKind.Constant,"setup"),"1 / G.count"),..flow.Setup] } }).Apply(p);
        var setupResult=await RunOne(setupFailure);
        var nodes=setupResult.Steps.Select(s=>s.Outputs.GetValueOrDefault("node")?.Text).ToList();
        Check(setupResult.State==TestRunState.Error && nodes.Contains("fault") && nodes.IndexOf("off")>nodes.IndexOf("fault")
            && !nodes.Contains("light"),"setup failure path");
        var legacy=new VisualProject("Extract",[new("value",BlockKind.Constant,"input",Value:2,Unit:"V"),
            new("abs",BlockKind.Absolute,"absolute",Input:"value",Unit:"V"),
            new("check",BlockKind.Check,"judge",Input:"abs",Low:1,High:3,Unit:"V")]);
        var extracted=ItemExtraction.Create(legacy,["abs"],"Magnitude","Magnitude");
        Check(extracted.Method.Inputs.Length==1 && extracted.Method.Outputs.Length==1 &&
            (await RunOne(extracted.Project)).Verdict==TestVerdict.Pass,"extraction");
        var old=VisualExamples.LoadSweep();
        Check((await RunOne(TestProgram.Import(old).Apply(old))).Verdict==(await RunOne(old)).Verdict,"legacy upgrade");
        await Resources(dir,p,profile);
        Console.WriteLine("Test program, typed calls, variable isolation, cleanup, handover and recovery passed.");
    }

    private static async Task Resources(string dir,VisualProject p,StationProfile profile)
    {
        var program=p.Program!;
        var env=program.Environment;
        VisualProject Change(ResourceRule rule)=>(program with { Environment=env with {Resources=[rule,..env.Resources[1..]]} }).Apply(p);
        var delayed=Change(env.Resources[0] with {CleanupDelayMs=120});
        using(var owner=new EnvironmentOwner())
        {
            var session=owner.Get(dir,delayed,StationPlan.For(delayed,profile));
            var source=session.Routes["A"].Where(r=>r.Rule.Role=="source");
            var a=await session.Acquire("A",source,default);
            var end=a!.DisposeAsync();
            var again=session.Acquire("B",source,default);
            Check(!again.IsCompleted && session.Snapshot().Any(v=>v.State=="清理中"),"handover race");
            await end;
            await a.DisposeAsync();
            await (await again)!.DisposeAsync();
            var load=session.Routes["A"].Where(r=>r.Rule.Role=="load");
            await using var held=await session.Acquire("A",load,default);
            using var cancel=new CancellationTokenSource();
            var pending=session.Acquire("B",load,cancel.Token);
            cancel.Cancel();
            try { await pending; throw new Exception("queue cancellation"); } catch(OperationCanceledException) { }
            Check(session.Snapshot().Single(r=>r.Resource=="LD-A").Users is ["A"],"cancel altered A");
        }
        var retained=Change(env.Resources[0] with {HoldUntilClose=true});
        using(var heldOwner=new EnvironmentOwner())
        {
            var session=heldOwner.Get(dir,retained,StationPlan.For(retained,profile));
            var a=await session.Acquire("A",session.Routes["A"].Where(r=>r.Rule.Role=="source"),default);
            await a!.DisposeAsync();
            Check(ResourceIntent.Pending(dir).Length==1 && session.Snapshot().Single(r=>r.Resource=="PS").Value==5,"keep until close");
            Rejected(()=>ResourceIntent.Pending(dir).Single().Review(dir,"in use"));
            Rejected(()=>new EnvironmentOwner().Get(dir,retained,StationPlan.For(retained,profile)));
        }
        Check(ResourceIntent.Pending(dir).Length==0,"final retirement");
        var channelProfile=profile with {Mappings=[new("load","LD",InstrumentAccess.Channels,2,new(){["A"]=1,["B"]=2})]};
        using(var channels=new EnvironmentOwner())
        {
            var session=channels.Get(dir,p,StationPlan.For(p,channelProfile));
            ResourceBinding[] Loads(string id)=>session.Routes[id].Where(r=>r.Rule.Role=="load").ToArray();
            await using var one=await session.Acquire("A",Loads("A"),default);
            await using var two=await session.Acquire("B",Loads("B"),default).WaitAsync(TimeSpan.FromSeconds(3));
            session.Set(Loads("A")[0],"A",1);
            session.Set(Loads("B")[0],"B",2);
            await one!.DisposeAsync();
            Check(session.Snapshot().Single(r=>r.Resource=="LD/CH2") is {Users:["B"],Value:2},"independent channel");
        }
        var bad=Change(env.Resources[0] with {RefuseCleanup=true});
        var first=new EnvironmentOwner();
        var f=first.Get(dir,bad,StationPlan.For(bad,profile));
        var lease=await f.Acquire("A",f.Routes["A"].Where(r=>r.Rule.Role=="source"),default);
        Rejected(()=>lease!.DisposeAsync().AsTask().GetAwaiter().GetResult());
        Rejected(first.Dispose);
        var intent=ResourceIntent.Pending(dir).Single();
        Rejected(()=>new EnvironmentOwner().Get(dir,p,StationPlan.For(p,profile)));
        Rejected(()=>(intent with {Generation=Guid.NewGuid()}).Review(dir,"test"));
        intent.Review(dir,"confirmed in simulation");
        Check(ResourceIntent.Pending(dir).Length==0,"review");
        // An installed Visual/7 release wrote these files before the shared engine owned them.
        var legacy=new ResourceIntent("PS","PS",Guid.NewGuid(),Guid.NewGuid(),DateTimeOffset.UtcNow);
        var key=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("PS"u8));
        var file=Path.Combine(ResourceIntent.Root(dir), key+".hold");
        File.WriteAllBytes(file,System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(legacy));
        Rejected(()=>new EnvironmentOwner().Get(dir,p,StationPlan.For(p,profile)));
        Check(ResourceIntent.Pending(dir).Single()==legacy,"read pre-migration Visual/7 hold");
        legacy.Review(dir,"simulated readback");
        Check(!File.Exists(file),"retired old hold");
        string malformed=Path.Combine(ResourceIntent.Root(dir),"broken.hold");
        File.WriteAllText(malformed,"{}");
        Rejected(()=>new EnvironmentOwner().Get(dir,p,StationPlan.For(p,profile)));
        File.Delete(malformed);
    }
}
