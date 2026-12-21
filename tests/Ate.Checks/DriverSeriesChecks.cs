using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Ate;
using Ate.DataFiles;
using Ate.Devices;
using Ate.DeviceSdk;
using Ate.Extensions;
using Ate.Scripts;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class StationChecks
{
    private static void FamilyRules()
    {
        DeviceOperation gain = new("gain", 1, 8, 0, Initial:1, Options:
            [new(1,"1x"), new(2,"2x"), new(4,"4x"), new(8,"8x")]);
        var only = new DeviceOperation("diagnose", OnlyOn:["high"]);
        var stop = new DeviceOperation("stop", Required:true);
        var a = new DeviceModel("low","基础",[],[new("gain",Allowed:[1,2])]);
        var b = new DeviceModel("high","扩展",[],[new("gain",Allowed:[2,4],Initial:4)]);
        DeviceFamily Make(DeviceModel first) => new([gain, only, stop], [first,b]);
        var family = Make(a);
        Check(family.Operations.Single(op => op.Method=="diagnose").OnlyOn.SequenceEqual(["high"]) &&
            family.Models[1].Supports("diagnose") && !family.Common.Any(op => op.Method=="diagnose"),
            "declared ownership and model-independent actions");
        Check(family.Common[0] is { Initial:null, Options:[{ Value:2 }] } &&
            family.Models[0].Supports("stop") && !family.Models[0].Supports("diagnose"), "true capability intersection");
        Reject(() => family.Resolve(null));
        Reject(() => family.Resolve("low").Check("gain",3));
        Reject(() => family.Resolve("high").Check("gain",1));
        foreach (var bad in new DeviceLimit[]
        {
            new("gain",0,4), new("gain",1,8,Allowed:[1,3]), new("gain",Allowed:[]), new("gain",Allowed:[2]),
            new("gain",Allowed:[1,1]), new("gain",1,null), new("gain",Initial:3), new("diagnose",1,2),
            new("missing",1,2)
        }) Reject(() => Make(a with { Limits=[bad] }));
        Reject(() => Make(a with { Disabled = ["stop"] }));
        Reject(() => Make(a with { Disabled = ["diagnose"] }));
        Reject(() => Make(a with { Limits = [new("diagnose",1,2)] }));
        Reject(() => Make(a with { Id="high" }));
        var disjoint = Make(a with { Limits = [new("gain",1,1)] });
        Check(!disjoint.Common.Any(o => o.Method == "gain"),"disjoint choices");
        a.Limits[0].Allowed![0] = 4;
        family.Resolve("low").Check("gain",1);
        Reject(() => family.Resolve("low").Check("gain",4));
        var triangles = new PeriodicWave(1,"triangle",[0,1,0,-1]);
        Check(triangles.Digest == new PeriodicWave(4,"other",[-0d,1,0,-1]).Digest &&
            triangles.Sample(.875) == -.5 && triangles.Sample(-.125) == -.5 && triangles.Sample(1) == 0,"period wrap and signed zero");
        Reject(() => new PeriodicWave(1,"too long",[..new double[8193]]));
        Reject(() => new PeriodicWave(1,"NaN",[1,double.NaN]));
        foreach (int start in new[] {35,36})
        {
            WaveSlotMap map = new("slot",0,start);
            Check(map.Encode(64,64) == start+63 && map.Decode(start,64)==1 && map.Decode(0,64)==0,"slot bijection");
            Reject(() => map.Decode(start-1,64));
            Reject(() => (map with { SineCode=start }).Validate(64));
        }
        Console.WriteLine("Driver SDK · variant capabilities, conflicting defaults, discrete intersections and immutable snapshots passed");
    }

    internal static async Task DriverSeries(string root,string[] executables)
    {
        var hosts = new[] { "Ate.Runner", "Ate.Runner.Headless" };
        if (executables.Length != 0 && (executables.Length != hosts.Length ||
            !executables.Select(Path.GetFileName).SequenceEqual(hosts.Select(h => Path.GetFileName(Binary(h)))) ||
            !executables.All(p => Path.IsPathFullyQualified(p) && File.Exists(p))))
            throw new ArgumentException("--driver-series accepts an optional pair of installed Runner and Headless paths.");
        var runners = hosts.ToDictionary(h => h, h => executables.Length == 0 ? Binary(h) : executables[Array.IndexOf(hosts,h)]);
        Directory.CreateDirectory(root);
        FamilyRules();
        var def = ExampleType("gain-box");
        var one = def with { Models=null, Actions=def.Actions.Where(a => a.OnlyOn==null).ToArray() };
        one.Validate();
        var standalone = DriverDraft.New(one.Domain);
        Check(standalone.Version==5 && standalone.Link.Model == null && standalone.Primitive.Options?.Length==4,"discrete field without a model table");
        Reject(() => (standalone with { Input=3 }).Check());
        Reject(() => (standalone with { Link=standalone.Link with { Model="extended" } }).Check());
        var domain = def.Domain;
        var draft = DriverDraft.New(domain);
        Check(draft.Version==5 && draft.Link.Model=="basic" && draft.Method=="setGain","first supported model method");
        var extended = draft with { Link=draft.Link with { Model="extended" } };
        Reject(() => (draft with { Input=8 }).Check());
        Reject(() => (extended with { Input=3 }).Check());
        Reject(() => (draft with { Method="diagnose", Input=0 }).Check());
        Reject(() => (draft with { Link=new("uart") }).Check());
        Reject(() => (draft with { Version=4 }).Check());
        Reject(() => (def with { Actions=[..def.Actions, new("alt","别名","write","ALT=","gain")] }).Validate());
        Check(!domain.Available(draft.Link).Any(p=>p.Method.Name=="diagnose") &&
            domain.Available(extended.Link).First().Default==4 &&
            domain.Available(extended.Link with { Model="compact" }).First().Options!.Length==2, "editor capabilities");
        var gain = InstallLine(extended);
        var installed = DriverPackage.Create(gain);
        Check(installed.Format=="ATE.NET/DeviceExtension/3","versioned package");
        var downgraded = installed with { Format="ATE.NET/DeviceExtension/2" };
        Reject(() => (downgraded with { Checksum=PluginPackage.Hash(new { downgraded.Format,downgraded.Driver,downgraded.Requires }) }).Check());
        Block Method(string method,string id,double? value=null)
        {
            var step = domain.Primitives.Single(p=>p.Method.Name==method).Block(id,"amp");
            return step with { Value=value ?? step.Value };
        }
        var serial = new VisualProject("GainRange",
        [
            Method("readGain","before"), new("two",BlockKind.Constant,"目标",Value:2,Unit:"count"),
            Method("setGain","set",8) with { Input="two" }, Method("readGain","after"),
            Method("setRate","rate",10000), Method("readRate","feedback"),
            Method("diagnose","diagnose") with { Disabled=true },
            new("ok",BlockKind.Check,"增益",Input:"after",Low:2,High:2,Unit:"count")
        ]) { DeviceRoles=[new("amp",gain,extended.Link)], FaultStation="" };
        serial = serial.WithSchema();
        var wiring = new StationProfile(["A","B"],StationMode.Batch,2,[
            new("amp","L",InstrumentAccess.Exclusive,1,new() { ["A"]=1 }) { Connection=draft.Link },
            new("amp","H",InstrumentAccess.Exclusive,1,new() { ["B"]=1 }) { Connection=extended.Link }
        ],3);
        Reject(() => (wiring with { Schema=2 }).Validate());
        Reject(() => StationPlan.For(serial,wiring with { Mappings=[wiring.Mappings[0],wiring.Mappings[1] with { Resource="L" }] }));
        foreach (var changed in new[] { Method("setGain","set",8), Method("setRate","rate",10001), Method("diagnose","diagnose") })
        {
            var invalid = serial with { Blocks=serial.Blocks.Select(s=>s.Id==changed.Id?changed:s).ToArray() };
            invalid.Validate();
            Reject(() => StationPlan.For(invalid,wiring));
        }
        var sweep = serial with { Blocks=[
            new("gains",BlockKind.Sweep,"增益",Values:"1,2,8", Unit:"count"),
            Method("setGain","write",1) with { Input="gains",Parent="gains" }] };
        sweep.Validate();
        Reject(() => StationPlan.For(sweep,wiring));
        var path = RunPackage.Publish(root, serial);
        foreach (var (runner,exe) in runners)
        foreach (var record in await DeviceRunner(runner,path,wiring,Path.Combine(root,"gain-"+runner),executable:exe))
        {
            var run = record.Run;
            bool basic = run.StationId == "A";
            Check(run.State==TestRunState.Completed && run.Verdict==TestVerdict.Pass &&
                Output(run,"before")["value"].Number==(basic?1:4) &&
                Output(run,"set")["deviceModel"].Text==(basic?"basic":"extended") &&
                Output(run,"after")["value"].Number==2,"common variant: "+string.Join(" ",run.Errors));
        }
        var attack = draft with { Source=draft.Source.Replace("\"GAIN=\" + input.gain.toFixed(0)","\"DIAG\"") };
        Check(attack.Source!=draft.Source,"different command");
        var wrong = await new DriverProbe(attack).RunAsync(Path.Combine(root,"probes"),false,default,DriverView.Text);
        Check(!wrong.Passed && !wrong.Log.Contains("TX  DIAG"),"alternate command cannot reach the wire");
        Console.WriteLine("Gain family · distinct model defaults, shared binding, preflight, protected optional command and approved station runs passed");
        await WaveDelivery(root,runners);
    }

    private static async Task WaveDelivery(string root,IReadOnlyDictionary<string,string> runners)
    {
        var spec = ExampleType("wave-generator");
        var draft = DriverDraft.New(spec.Domain);
        var driver = InstallLine(draft);
        Reject(() => (spec with { Waveform=spec.Waveform! with { SineCode=36 } }).Validate());
        Reject(() => (spec with { Registers=spec.Registers.Select(r=>r.Unit=="V"?r with { Maximum=32 }:r).ToArray() }).Validate());
        Reject(() => (spec with { Actions=spec.Actions.Select(a=>a.Kind=="off"?a with { OnlyOn=["extended"] }:a).ToArray() }).Validate());
        Reject(() => (spec with { Actions=spec.Actions.Select(a=>a.Name=="readWave"?a with { OnlyOn=null }:a).ToArray() }).Validate());
        var old = DriverDraft.New(ExampleType("fy3900").Domain);
        Check(DeviceAuthor.FromDraft(old).Schema==5 && DeviceAuthor.FromDraft(draft).Schema==6,"both custom draft versions");
        Reject(() => DeviceAuthor.FromDraft(draft with { Input=1 }));
        foreach (var (input,command) in new[] { (0,"WMW0"),(1,"WMW36"),(64,"WMW99") })
        {
            var probe = await new DriverProbe(draft with { Input=input }).RunAsync(Path.Combine(root,"probes"), false, default, DriverView.Text);
            Check(probe.Passed && probe.Log.Contains("TX  "+command+@"\x0A"),"CH1 fixture "+probe.Log);
        }
        var read = await new DriverProbe(draft with { Method="readWave" }).RunAsync(Path.Combine(root,"probes"), false, default, DriverView.Text);
        Check(read.Passed && read.Log.Contains(@"RMW\x0A") && read.Log.Contains(@"RX  0\x0A"), "read slot fixture "+read.Log);
        var forged = draft with { Method="readWave", Source=draft.Source.Replace("slot: Number(reply) === 0 ? 0","slot: Number(reply) === 0 ? 1") };
        var falseRead = await new DriverProbe(forged).RunAsync(Path.Combine(root,"probes"),false,default,DriverView.Text);
        Check(forged.Source != draft.Source && !falseRead.Passed && falseRead.Log.Contains(@"RX  0\x0A"),"script cannot report another slot");
        var alternate = spec with
        {
            Waveform = spec.Waveform! with { FirstCode=35 },
            Actions = spec.Actions.Select(a => a.Command switch
            {
                "WMW" => a with { Command="WFW" }, "RMW" => a with { Command="RFW" }, _ => a
            }).ToArray()
        };
        alternate.Validate();
        foreach (var (input,command) in new[] { (0,"WFW0"),(1,"WFW35"),(64,"WFW98") })
        {
            var probe = await new DriverProbe(DriverDraft.New(alternate.Domain) with { Input=input })
                .RunAsync(Path.Combine(root,"probes"),false,default,DriverView.Text);
            Check(probe.Passed && probe.Log.Contains("TX  "+command+@"\x0A"),"second slot mapping "+probe.Log);
        }
        var reduced = spec with { Models = [spec.Models![0] with { Limits=[new("selectWave",0,8)] },spec.Models[1]] };
        reduced.Validate();
        var limited = DriverDraft.New(reduced.Domain);
        (limited with { Input=8 }).Check();
        Reject(() => (limited with { Input=9 }).Check());
        Reject(() => (reduced with { Models=[reduced.Models![0] with { Limits=[new("selectWave",1,8,Initial:1)] },reduced.Models[1]] }).Validate());
        Reject(() => (reduced with { Models=[reduced.Models![0],reduced.Models[1] with { Limits=[new("selectWave",0,8)] }] }).Validate());
        string source = Path.Combine(root,"triangle.csv");
        File.Copy(Path.Combine(AppContext.BaseDirectory,"Fixtures","Devices","triangle.csv"),source);
        var triangle = new PeriodicWave(64,"三角",[..WaveCsv.Read(source)]);
        File.Delete(source);
        var pulse = new PeriodicWave(1,"不对称",[0,1,0,0]);
        var scope = StandardDomains.Scope;
        var stim = new DeviceRole("stim",driver,draft.Link) { Waveforms=[triangle,pulse] };
        var meter = new DeviceRole("scope",SimulationRuntime.Driver(scope,"JavaScript"),new("uart"));
        Block Set(string method,string id,double value=0) =>
            spec.Domain.Primitives.Single(p=>p.Method.Name==method).Block(id,stim.Id) with { Value=value };
        Block Capture(string id,string coupling="DC") => scope.Primitives[0].Block(id,meter.Id) with
            { Settings=Settings(scope,("timebase.count","16"),("timebase.interval","125"),("coupling",coupling)) };
        var project = new VisualProject("WaveSlots",[
            Set("readWave","initial"), Capture("zero"), Set("setFrequency","freq",1000), Set("setAmplitude","vpp",2),
            Set("selectWave","choose",64), Set("readWave","checkSlot"), Set("enable","on"), Capture("triangle"),
            new("span",BlockKind.Span,"峰峰值",Input:"triangle",Unit:"V"),
            new("amplitude",BlockKind.Check,"输出幅度",Input:"span",Low:2,High:2,Unit:"V"),
            new("record",BlockKind.Report,"幅度记录",Input:"span",Unit:"V"),
            Set("selectWave","change",1), Capture("pulse"), Capture("ac","AC"),
            Set("disable","off"), Capture("closed")
        ]) { DeviceRoles=[stim,meter], FaultStation="" };
        project = project.WithSchema();
        project.Validate();
        var renamed = DeviceAuthor.Change(project,stim.Id,new("generator",driver,draft.Link));
        DeviceSelection.CheckRebind(project,renamed);
        Check(renamed.DeviceRoles![0].Waveforms == stim.Waveforms, "immutable wave bank retained");
        Reject(() => DeviceAuthor.Change(project with { Blocks=[] },stim.Id,null));
        var other = renamed.DeviceRoles[0] with { Waveforms=[new(64,"不同",[1,0]),pulse] };
        Reject(() => DeviceSelection.CheckRebind(project,renamed with { DeviceRoles=[other,meter] }));
        var full = Enumerable.Range(1,9).Select(i => new PeriodicWave(i,"满量程",[..new double[8192]])).ToArray();
        Reject(() => (project with { Blocks=[], DeviceRoles=[stim with { Waveforms=full }] }).Validate());
        Reject(() => (project with { DeviceRoles=[stim with { Waveforms=[triangle] }, meter] }).Validate());
        Reject(() => (project with { DeviceRoles=[stim with { Waveforms=[triangle,triangle] },meter] }).Validate());
        Reject(() => (project with { DeviceRoles=[stim,meter with { Waveforms=[triangle] }] }).Validate());
        var downgraded = new { Format="ATE.NET/Visual/5", Version=1, Project=project with { Schema=5 }, Checksum="", MinimumRunner=5 };
        var checksum=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(downgraded,VisualProject.Json)));
        Reject(() => RunPackage.FromSnapshot(JsonSerializer.SerializeToUtf8Bytes(downgraded with { Checksum=checksum },VisualProject.Json)));
        var path = RunPackage.Publish(root,project);
        var package = RunPackage.Open(path);
        Check(package.FormatName=="ATE.NET/Visual/6" && package.Visual!.Digest()==project.Digest(),"v6 waveform round trip");
        var wiring = new StationProfile(["A","B"],StationMode.Batch,2,[
            new("stim","shared",InstrumentAccess.Exclusive,1,new() { ["A"]=1,["B"]=1 }) { Connection=draft.Link }
        ],3);
        var denied = wiring with { Mappings=[
            wiring.Mappings[0] with { Ports=new() { ["A"]=1 } },
            wiring.Mappings[0] with { Ports=new() { ["B"]=1 },Resource="other",Connection=draft.Link with { Model="basic" } }] };
        Reject(() => package.WithStations(denied));
        foreach (var (program,exe) in runners)
        {
            string storage = Path.Combine(root,program);
            await RejectWaveModel(exe,path,denied,storage+"-bad");
            var saved = await DeviceRunner(program,path,wiring,storage,executable:exe);
            foreach (var item in saved)
            {
                var run=item.Run;
                Check(run.Verdict==TestVerdict.Pass && run.State==TestRunState.Completed &&
                    Output(run,"initial")["value"].Number==0 && Output(run,"checkSlot")["value"].Number==64 &&
                    Output(run,"span")["value"].Number==2 && Output(run,"checkSlot")["waveDigest"].Text==triangle.Digest &&
                    Output(run,"change")["waveDigest"].Text==pulse.Digest, "run and readbacks "+string.Join(" ",run.Errors));
                void Expect(string name,string digest,bool enabled,double[] cycle)
                {
                    var op = Output(run,name);
                    var trace = item.Traces.Single(t=>t.Source==Guid.Parse(op["wave"].Text!) && t.Run==run.StationRunId);
                    Check(op["excitationEnabled"].Boolean == enabled && op["waveDigest"].Text==digest &&
                        op["excitationRole"].Text=="stim" && op["excitationModel"].Text=="extended" &&
                        trace.Samples.Length==16 && trace.Samples.Select((v,i)=>Math.Abs(v-cycle[i%cycle.Length])).Max() < 1e-6,
                        "sampled "+name+" "+string.Join(",",trace.Samples));
                }
                Expect("zero","sine",false,[0]);
                Expect("triangle",triangle.Digest,true,[0,.5,1,.5,0,-.5,-1,-.5]);
                Expect("pulse",pulse.Digest,true,[0,.5,1,.5,0,0,0,0]);
                Expect("ac",pulse.Digest,true,[-.25,.25,.75,.25,-.25,-.25,-.25,-.25]);
                Expect("closed",pulse.Digest,false,[0]);
                void Corrupt(string node,string key,TestValue? value)
                {
                    var original = run.Steps.Single(s => s.Outputs.GetValueOrDefault("node")?.Text==node);
                    var fields = original.Outputs.ToDictionary();
                    Check(fields.Remove(key),key);
                    if (value != null) fields[key] = value;
                    var tampered = run with { Steps=run.Steps.Select(s => s==original ? original with { Outputs=fields } : s).ToArray() };
                    Reject(() => DeviceEvidence.Verify(project,wiring,tampered));
                }
                Corrupt("triangle","waveDigest",TestValue.String(pulse.Digest));
                Corrupt("triangle","waveSlot",null);
                Corrupt("triangle","excitationEnabled",TestValue.String("true"));
                Corrupt("triangle","excitationModel",TestValue.String("basic"));
                Corrupt("choose","deviceInput",TestValue.Numeric(0));
                Corrupt("choose","capabilitiesDigest",TestValue.String("changed"));
            }
        }
        Console.WriteLine("Arbitrary wave · CH1 codes, live slot changes, cyclic interpolation, AC/DC and shared reset across both Runners passed");
        await CheckOutputHandover(root,package,wiring,"on",draft.Link);
        DeviceExtensionStore.Local.Update(c=>c.Disable(driver.Digest).Remove(driver.Digest));
        foreach (var program in runners.Keys)
        {
            string storage = Path.Combine(root,program);
            await VisualChecks.VerifyBatch(storage);
            using var data = new PortableData(Directory.EnumerateFiles(storage,"*.atedata",SearchOption.AllDirectories).Single());
            foreach (var station in data.Stations)
            {
                var cells = Enumerable.Range(0, station.PublicPages.Length).SelectMany(page=>data.Values(station,page)).ToArray();
                var capture = station.Calls.Single(c=>c.Node=="triangle");
                Check(cells.Any(c=>c.Call==capture.Id && c.Path=="triangle/waveDigest" && c.Value==triangle.Digest) &&
                    cells.Any(c=>c.Call==capture.Id && c.Path=="triangle/excitationModel" && c.Value=="extended") &&
                    cells.All(c=>c.Value?.Contains("WMW")!=true && c.Value?.Contains("module.exports")!=true), "portable stimulus proof");
            }
        }
        Console.WriteLine("Offline · verified per-call model, slot and waveform identity after uninstall passed");
    }

    private static async Task RejectWaveModel(string program,string package,StationProfile profile,string storage)
    {
        var file = storage + ".atestations";
        profile.Save(file);
        var info = new ProcessStartInfo(program) { UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardError=true, RedirectStandardOutput=true,
            ArgumentList={ "--stations",file,"--run",package,storage,"deniedA","deniedB" } };
        using var process = Process.Start(info)!;
        var error=process.StandardError.ReadToEndAsync();
        var output=process.StandardOutput.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(25)); }
        finally { if(!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } }
        string message=await error+await output;
        Check(process.ExitCode!=0 && message.Contains("basic") && message.Contains("B") && message.Contains("stim") &&
            (!Directory.Exists(storage) || !Directory.EnumerateDirectories(storage).Any(d=>Guid.TryParse(Path.GetFileName(d),out _))),
            "expected early model rejection "+message);
    }
}
