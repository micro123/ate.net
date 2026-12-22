using Ate;
using Ate.Devices;
using Ate.DeviceSdk;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class StationChecks
{
    internal static async Task CompositeDevices(string root)
    {
        var models = SimulationRuntime.CompositeExamples();
        var m1 = models[0];
        var m2 = models[1];
        var p1 = m2.Port("p1");
        var mix = p1 with { AllowTogether=[["dc","monitor"],["monitor","load"],["dc","load"],["load","monitor"],["dc"]] };
        Check(mix.Normalize().AllowTogether.Length==4 && !mix.Allows(["dc","monitor","load"]), "full set required");
        Check(p1.Allows(["dc","monitor"]) && p1.Allows(["ac"]) && !p1.Allows(["ac","monitor"]) &&
            !p1.Allows(["dc","dc"]), "exclusive functions and implicit singles");
        Reject(()=>(p1 with { Functions=["dc"] }).Validate());
        Reject(()=>(p1 with { Transitions=[new("dc","load","off-verify"),new("dc","load","other")] }).Validate());
        Reject(()=>(m2 with { Ports=[p1,p1] }).Validate());
        Reject(()=>(m2 with { PowerLimitW=double.NaN }).Validate());
        var dc = new DeviceUsage("p1","dc",120);
        Check(m2.Conflict([dc,new("p2","dc",80)])==null &&
            m2.Conflict([dc,new("p2","dc",120)])!.Contains("40 W") &&
            (m2 with {IndependentPorts=false}).Conflict([dc,new("p2","load")])!=null,"shared physical budget");
        var trial = new CompositeTrial("p1","load",12,TrialTiming.Simultaneous,DevicePlacement.Same);
        Check(trial.Conflict(m1,"p1")!=null && trial.Conflict(m2,"p2")==null &&
            (trial with {Placement=DevicePlacement.Separate}).Conflict(m2,"p2")!=null, "candidate selection");
        Check((trial with { Timing=TrialTiming.Reverse }).Conflict(m1,"p1")!=null, "one-way transition");
        var concurrent=m1 with {Ports=[m1.Port("p1") with {AllowTogether=[["dc","load"]]}]};
        Check(trial.Conflict(concurrent,"p1")==null &&
            (trial with { Timing=TrialTiming.Reverse }).Conflict(concurrent,"p1")!=null,
            "a concurrent group is not authorization to switch modes");
        var multi = trial.Example(m2,"p2");
        var setup = multi.Composition!;
        var power = setup.Bindings[0];
        var load = setup.Bindings[1];
        void Invalid(CompositeSetup changed) => Reject(()=>VisualRun.Check(multi with {Composition=changed}));
        Invalid(setup with {Bindings=[power,load with {Port="p1"}]});
        Invalid(setup with {Points=[setup.Points[0] with {Voltage=12},setup.Points[1]]});
        Invalid(setup with {Bindings=[power,load with {Instrument="second"}]});
        Invalid(setup with {Bindings=[power]});
        Invalid(setup with {Points=[new("supply",double.NaN,5),setup.Points[1]]});
        Invalid(setup with {Bindings=[power,power]});
        Invalid(setup with {Requirements=[new(["supply","supply"],true,DevicePlacement.Same)]});
        Invalid(setup with {Requirements=[new(["supply","load"],true,DevicePlacement.Separate)]});
        Invalid(setup with {Models=[m2 with {IndependentPorts=false}]});
        Invalid(setup with {Models=[m2 with {Ports=[p1 with {Transitions=[new("load","dc","unknown")]}]}]});
        Reject(()=>VisualRun.Check(multi with {DeviceRoles=[multi.DeviceRoles![0] with
            {Driver=SimulationRuntime.Driver(SimulationRuntime.Source,"C#")},multi.DeviceRoles![1]]}));
        var script=CompositePolicy.Source(new(m2));
        Check(script.Contains("p1_dc_setVoltage") && script.Contains("p2_dc_setVoltage") &&
            script.Contains("p1_ac_setFrequency") && script.Contains("p1:monitor:READ?"),"routed JS template");
        Console.WriteLine("PASS composite groups, transitions, power, environment constraints and routing");
        var renamed=DeviceAuthor.Change(multi,"supply",multi.DeviceRoles![0] with {Id="primary"});
        VisualRun.Check(renamed);
        Check(renamed.Composition!.Find("primary")?.Port=="p1" &&
            renamed.Composition.Point("primary")?.Voltage==24 && renamed.Composition.Requirements[0].Roles[0]=="primary",
            "renamed role retains operating point and constraints");
        var separate=multi with {Composition=setup with
        {
            Bindings=[power,load with { Instrument="second",Port="p1",Model="m1" }],
            Models=[m1,m2],Requirements=[new(["supply","load"],true,DevicePlacement.Separate)]
        }};
        VisualRun.Check(separate);
        Reject(()=>StationPlan.For(separate,new(["A"],StationMode.Batch,1,[
            new("supply","BOX",InstrumentAccess.Exclusive,1,new(){["A"]=1}),
            new("load","box",InstrumentAccess.Exclusive,1,new(){["A"]=1})])));

        static void Pass(TestRunResult run)
        {
            Check(run.State==TestRunState.Completed && run.Verdict==TestVerdict.Pass,
                run.State+" "+run.Verdict+" "+string.Join(", ",run.Errors));
            Check(run.Steps.Where(s=>s.Outputs.ContainsKey("identity")).Select(s=>s.Outputs["identity"].Text).Distinct().Count()==1,
                "expected one physical session");
        }
        async Task<TestRunResult> Run(VisualProject project)
        {
            VisualRun.Check(project);
            using var host=RunPackage.Open(RunPackage.Publish(root,project)).WithStations(new(["A"],StationMode.Batch,1,[]));
            var run=(await host.RunAsync(root,[new("A","D1")],default)).Results.Single();
            Pass(run);
            DeviceEvidence.Verify(project,null,run);
            return run;
        }

        var loaded=await Run(multi);
        Check(Output(loaded,"supplyRead")["compositeMethod"].Text=="p1_dc_readback" &&
            Output(loaded,"loadRead")["compositeMethod"].Text=="p2_load_readLoad" &&
            Output(loaded,"loadRead")["compositeDriverDigest"].Text==new CompositeContract(m2).DriverDigest,
            "cross-port evidence");
        using (var two=RunPackage.Open(RunPackage.Publish(root,separate)).WithStations(new(["A"],StationMode.Batch,1,[])))
        {
            var run=(await two.RunAsync(root,[new("A","separate")],default)).Results.Single();
            Check(run.State==TestRunState.Completed && run.Verdict==TestVerdict.Pass &&
                Output(run,"supplyRead")["identity"].Text!=Output(run,"loadRead")["identity"].Text,
                "separate device placement must open two sessions");
        }
        var dynamicSet=multi with {Blocks=[new("v",BlockKind.Constant,"目标电压",Value:25,Unit:"V"),
            ..multi.Blocks.Select(b=>b.Id=="supplySet"? b with {Input="v"}:b)]};
        using (var invalid=RunPackage.Open(RunPackage.Publish(root,dynamicSet)).WithStations(new(["A"],StationMode.Batch,1,[])))
        {
            var rejected=(await invalid.RunAsync(root,[new("A","upperBound")],default)).Results.Single();
            Check(rejected.State!=TestRunState.Completed &&
                !rejected.Steps.Any(s=>s.Outputs.ContainsKey("compositeMethod")),"dynamic work point must fail before dispatch");
        }
        await Run(trial.Example(concurrent,"p1"));
        await Run((trial with { SecondFunction="monitor" }).Example(m2,"p1"));
        var dual=(trial with { SecondFunction="dc",SecondVoltage=16 }).Example(m2,"p2");
        var measured=await Run(dual);
        Check(Output(measured,"supplyRead")["value"].Number==24 && Output(measured,"auxRead")["value"].Number==16,
            "two independent outputs");
        var acModel=m2 with {Ports=[p1,m2.Port("p2") with {Functions=["ac"]}]};
        var ac=(trial with {SecondFunction="ac",SecondVoltage=220}).Example(acModel,"p2");
        var acRun=await Run(ac);
        Check(Output(acRun,"acRead")["deviceReading"].Fields["frequency"].Number==60,"AC frequency");
        var standalone=(ac with {Composition=null,DeviceRoles=[ac.DeviceRoles![1]],
            Blocks=ac.Blocks.Where(b=>b.Id.StartsWith("ac")).ToArray()}).WithSchema();
        Check(standalone.Schema==9,"new AC interface requires new Runner");
        await Run(standalone);
        Console.WriteLine("PASS executable package, JS readbacks, monitor, AC and dual DC");

        var switched=(trial with {Timing=TrialTiming.Forward}).Example(m1,"p1");
        await Run(switched);
        var simultaneous=switched.Composition!.Requirements.Single() with {Simultaneous=true};
        Reject(()=>VisualRun.Check(switched with {Composition=switched.Composition with {Requirements=[simultaneous]}}));
        Reject(()=>VisualRun.Check(switched with {Composition=switched.Composition! with {
            Models=[m1 with {Ports=[m1.Port("p1") with { Transitions=[] }]}] }}));
        Console.WriteLine("PASS verified shared-port handover");
        var stations = new[] { "A","B" };
        InstrumentMapping Wire(string role, string port, string fault="none") =>
            new(role,"bench",InstrumentAccess.Exclusive,1,new() { ["A"]=1,["B"]=1 })
            { CompositePort=port, Connection=new("uart",Fault:fault) };
        var shared = new StationProfile(stations,StationMode.Independent,2,[Wire("supply","p1"),Wire("load","p1")],4);
        var decoded = StationProfile.Decode(shared.Encode());
        Reject(()=>StationPlan.For(multi,decoded));
        Reject(()=>StationPlan.For(multi,decoded with {Mappings=[Wire("supply","p1"),Wire("load","p2","late")]}));
        Reject(()=>StationPlan.For(multi,decoded with {Mappings=[Wire("supply","p1"),Wire("load","p8")]}));
        Reject(()=>(decoded with {Schema=2}).Validate());
        var opposite = decoded with {Mappings=[Wire("supply","p2"),Wire("load","p1")]};
        var multiPath=RunPackage.Publish(root,multi);
        string body=File.ReadAllText(multiPath);
        Check(body.Contains("ATE.NET/Visual/9") && body.Contains("\"MinimumRunner\":9"),"new package reader");
        Reject(()=>RunPackage.FromSnapshot(System.Text.Encoding.UTF8.GetBytes(body.Replace("\"MinimumRunner\":9","\"MinimumRunner\":8"))));
        using(var host=RunPackage.Open(multiPath).WithStations(opposite))
        {
            var run=(await host.RunAsync(root,[new("B","mapped")],default)).Results.Single();
            Pass(run);
            Check(Output(run,"loadRead")["channel"].Text=="p1","station override");
            DeviceEvidence.Verify(multi,opposite,run);
            Reject(()=>DeviceEvidence.Verify(multi,null,run));
        }
        foreach (string runner in new[]{"Ate.Runner","Ate.Runner.Headless"})
        {
            var profile=StationProfile.Read("examples/stations/composite-2.atestations");
            var records=await DeviceRunner(runner,multiPath,profile,Path.Combine(root,runner));
            foreach (var record in records)
            {
                Pass(record.Run);
                DeviceEvidence.Verify(multi,profile,record.Run);
                Check(Output(record.Run,"supplyRead")["compositeMethod"].Text=="p2_dc_readback",
                    runner+" did not apply the frozen station port");
            }
        }
        Console.WriteLine("PASS desktop and headless Runner processes, shared instrument and verified archives");
        var path=RunPackage.Publish(root,switched);
        using(var host=RunPackage.Open(path).WithStations(shared))
        {
            Pass((await host.RunAsync(root,[new("A","forward")],default)).Results.Single());
            var reverse=(await host.RunAsync(root,[new("B","reverse")],default)).Results.Single();
            Check(reverse.State!=TestRunState.Completed && !reverse.Steps.Any(s=>s.Outputs.GetValueOrDefault("node")?.Text?.EndsWith("_supplyOn")==true) &&
                host.Resources.All(r=>r.State=="可用"),
                "unapproved reverse handoff between stations");
        }
        var back = m1 with {Ports=[m1.Port("p1") with {Transitions=[..m1.Port("p1").Transitions,new("load","dc","off-verify")]}]};
        var repeat = (trial with {Timing=TrialTiming.Forward}).Example(back,"p1");
        using(var host=RunPackage.Open(RunPackage.Publish(root,repeat)).WithStations(decoded))
        {
            var first = (await host.RunAsync(root,[new("A","first")],default)).Results.Single();
            var next = (await host.RunAsync(root,[new("B","next")],default)).Results.Single();
            Pass(first);
            Pass(next);
            string Identity(TestRunResult run)=>run.Steps.First(s=>s.Outputs.ContainsKey("identity")).Outputs["identity"].Text!;
            Check(Identity(first)==Identity(next),"two stations must share the physical session");
        }
        Console.WriteLine("PASS station port overrides and cross-job transition direction");
        var failed = shared with {Mappings=[Wire("supply","p1","stuckon"),Wire("load","p1","stuckon")]};
        var broken = RunPackage.Open(path).WithStations(failed);
        try
        {
            var result=(await broken.RunAsync(root,[new("A","failure")],default)).Results.Single();
            Check(result.State!=TestRunState.Completed && broken.Resources.Single(r=>r.Resource=="bench").State=="已隔离" &&
                !result.Steps.Any(s=>s.Outputs.GetValueOrDefault("node")?.Text?.EndsWith("_loadOn")==true),"failure must block mode change");
            Reject(()=>broken.RunAsync(root,[new("B","blocked")],default).GetAwaiter().GetResult());
        }
        finally { try {broken.Dispose();} catch(AggregateException) {} }
        Check(ResourceIntent.Pending(root).Single().Resource=="bench","parent device must be quarantined");
        ResourceIntent.Pending(root).Single().Review(root,"simulation reset confirmed");
        Console.WriteLine("PASS failed shutdown quarantines the composite device");
    }
}
