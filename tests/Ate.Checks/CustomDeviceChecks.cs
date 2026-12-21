using System.Text;
using Ate;
using Ate.DataFiles;
using Ate.Devices;
using Ate.Extensions;
using Ate.Scripts;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class StationChecks
{
    private static LineDefinition ExampleType(string name) => LineDefinition.Import(
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Devices", name + ".atedevice")));

    private static DeviceDriver InstallLine(DriverDraft draft)
    {
        var driver = draft.Check();
        var package = DriverPackage.Create(driver);
        DeviceExtensionStore.Local.Update(c => c.Install(package).Enable(driver.Digest, DeviceAudience.Both));
        return driver;
    }

    internal static async Task CustomDevices(string root)
    {
        Directory.CreateDirectory(root);
        var source = ExampleType("fy3900");
        var sensor = ExampleType("lamp");
        var a = DriverDraft.New(source.Domain) with { Method = "setFrequency", Input = 123.123456 };
        var b = DriverDraft.New(sensor.Domain);
        var path = Path.Combine(root, "custom.atebench");
        a.Save(path);
        Check(DriverDraft.Open(File.ReadAllBytes(path)) == a, "definition and source round trip");
        Reject(() => LineDefinition.Import(Encoding.UTF8.GetBytes(source.Encode().Replace("{\"Id\":", "{\"Id\":\"extra\",\"Id\":"))));
        Reject(() => (source with { Actions = source.Actions.Where(m => m.Kind != "off").ToArray() }).Validate());
        foreach (var bad in new[] { "WMN1", "WMF20", "F\n", "WMN0", "", " WMF" })
            Reject(() => (source with { Actions = [source.Actions[0] with { Command = bad }, ..source.Actions.Skip(1)] }).Validate());
        Reject(() => (source with { OffCode = "255" }).Validate());
        Reject(() => (source with { Version = 0 }).Validate());
        Reject(() => (a with { Input = 123.1234567 }).Check());
        Reject(() => (a with { Interface = SimulationRuntime.Meter.Contract.Identity }).Check());
        Reject(() => (a with { Version = 3 }).Check());
        Reject(() => (a with { Source = a.Source.Replace("readOutput()", "different()") }).Check());
        var package = DriverPackage.Create(a.Check());
        var archive = Path.Combine(root, "custom.ateext");
        package.Save(archive);
        var reopened = DriverPackage.Read(archive);
        Check(reopened.Format == "ATE.NET/DeviceExtension/2" && reopened.Driver == a.Check(), "new extension reader");
        Reject(() => (package with { Format = "ATE.NET/DeviceExtension/1" }).Check());
        Reject(() => (package with { Driver = package.Driver with { Definition = sensor.Encode() } }).Check());
        var locked = DeviceCatalog.Empty.Install(reopened);
        Reject(() => locked.Authorize(reopened.Driver, DeviceAudience.Studio));
        locked = locked.Enable(reopened.Driver.Digest, DeviceAudience.Studio);
        Reject(() => locked.Authorize(reopened.Driver, DeviceAudience.Runner));
        var mismatch = source with { Title = "不同的接口" };
        var incompatible = SimulationRuntime.Driver(mismatch.Domain, "JavaScript", id:"other");
        Reject(() => locked.Install(DriverPackage.Create(incompatible)));
        DeviceHost.CheckContracts([reopened.Driver, reopened.Driver]);
        Reject(() => DeviceHost.CheckContracts([reopened.Driver, incompatible]));
        Console.WriteLine("Custom definitions · strict fields, unique commands, bounds, cleanup, contract identity, v2 and grants passed");

        async Task<ProbeReport> Probe(DriverDraft d, bool expect)
        {
            var report = await new DriverProbe(d).RunAsync(Path.Combine(root, "probes"), false, default, DriverView.Text);
            Check(report.Passed == expect, $"{d.Method}: {report.Summary}   {report.Log}   {string.Join(",", report.Result?.Errors ?? [])}");
            return report;
        }
        var frequency = await Probe(a, true);
        Check(frequency.Log.Contains(@"WMF123.123456\x0A") && frequency.Log.Contains(@"WMN0\x0A") &&
            frequency.Log.Contains(@"RMN\x0A") && !frequency.Enabled, "exact request and host cleanup " + frequency.Log);
        var on = await Probe(a with { Method = "enable", Input = 0 }, true);
        Check(on.Log.Contains(@"WMN1\x0A") && on.Log.Contains(@"RX  \x0A") && !on.Enabled, "empty LF acknowledgement");
        var indicator = await Probe(b, true);
        Check(indicator.Summary.Contains("2.5") && indicator.Log.Contains(@"FLASH?\x0A"), "read-only simulated sensor");
        await Probe(a with { Source = a.Source.Replace("WMF", "WMA") }, false);
        await Probe(b with { Source = b.Source.Replace("Number(reply)", "99") }, false);
        await Probe(b with { Source = b.Source.Replace("transport.exchange(\"FLASH?\")", "\"2.5\"") }, false);
        await Probe(b with { Source = b.Source.Replace("return {rate:", "transport.exchange('FLASH?'); return {rate:") }, false);
        foreach (string fault in new[] { "late", "malformed" })
            await Probe(b with { Link = new("uart", 150, Fault: fault) }, false);
        var failed = await Probe(a with { Method = "enable", Input = 0, Link = new("uart", Fault:"stuckon") }, false);
        Check(failed.Isolated && failed.Enabled, "failed shutdown did not hand over");
        Console.WriteLine("Virtual UART · independent requests and outputs, missing/duplicate IO, fault, timeout and isolation passed");
        await CustomDelivery(root, a, b);
    }

    private static async Task CustomDelivery(string root, DriverDraft a, DriverDraft b)
    {
        // A JS global and the source register would both leak to the second station without handover.
        var code = "let reads = 0;\n" + a.Source.Replace("readFrequency() {",
            "readFrequency() { if (++reads > 2) throw new Error('retained station global');");
        var fy = InstallLine(a with { Source = code });
        var lamp = InstallLine(b);
        var variant = ExampleType("lamp") with { Actions = [new("readFlash","测量闪烁频率","read","F?","rate")] };
        var alt = InstallLine(DriverDraft.New(variant.Domain) with { Id = "lamp-alt" });
        var scope = StandardDomains.Scope;
        var ports = new DeviceRole[]
        {
            new("source", fy, a.Link), new("indicator", lamp, b.Link), new("alt", alt, b.Link),
            new("scope", SimulationRuntime.Driver(scope, "JavaScript"), new("uart"))
        };
        Block Method(string name, double? argument = null)
        {
            var step = fy.Domain.Primitives.Single(p => p.Method.Name == name).Block(name, "source");
            return step with { Value = argument ?? step.Value };
        }
        Block Capture(string name) => scope.Primitives[0].Block(name, "scope") with
            { Settings = Settings(scope, ("timebase.interval", "25")) };
        var program = new VisualProject("SignalTest",
        [
            Method("readFrequency") with { Id = "initial" },
            Method("sine"), Method("setFrequency",1000), Method("setAmplitude",2), Method("enable"),
            Method("readFrequency"), Method("readOutput"), Capture("wave"),
            Method("setFrequency",2000) with { Id = "nextHz" }, Method("setAmplitude",1) with { Id = "nextV" },
            Capture("nextWave"), Method("disable"), Capture("offWave"),
            lamp.Domain.Primitives[0].Block("flash","indicator"), alt.Domain.Primitives[0].Block("second","alt"),
            new("limits", BlockKind.Check, "闪烁频率", Input:"flash", Unit:"Hz", Spec:"闪烁")
        ]) { DeviceRoles = ports, Specs = [new("闪烁","Hz",2,3)], FaultStation = "" };
        program = program.WithSchema();
        VisualRun.Check(program);
        Check(program.Schema == 5, "new reader");
        Reject(() => VisualRun.Check(program with { Schema = 4 }));
        var path = RunPackage.Publish(root, program);
        var package = RunPackage.Open(path);
        Check(package.FormatName == "ATE.NET/Visual/5", "visual/5");
        Reject(() => RunPackage.FromSnapshot(Encoding.UTF8.GetBytes(File.ReadAllText(path).Replace("\"MinimumRunner\":5", "\"MinimumRunner\":4"))));
        var wiring = new StationProfile(["A","B"], StationMode.Batch, 2,
            [new("source", "G1", InstrumentAccess.Exclusive, 1, new() { ["A"] = 1, ["B"] = 1 })]);
        Reject(() => package.WithStations(wiring with { Mappings = [wiring.Mappings[0] with { Capacity = 2 }] }));
        Reject(() => package.WithStations(wiring with { Mappings = [wiring.Mappings[0] with { Access = InstrumentAccess.Channels,
            Capacity = 2, Ports = new() { ["A"] = 1, ["B"] = 2 } }] }));
        Reject(() => package.WithStations(wiring with { Mappings = [wiring.Mappings[0] with { Ports = new() { ["A"] = 1 } }] }));
        var desktop = await DeviceRunner("Ate.Runner", path, wiring, Path.Combine(root,"desktop"));
        var headless = await DeviceRunner("Ate.Runner.Headless", path, wiring, Path.Combine(root,"headless"));
        foreach (var item in desktop.Concat(headless))
        {
            var run = item.Run;
            Check(run.State == TestRunState.Completed && run.Verdict == TestVerdict.Pass && run.EvidenceComplete,
                "custom device result " + string.Join(" ",run.Errors));
            Check(Output(run,"initial")["value"].Number == 1000 && Output(run, "readFrequency")["value"].Number == 1000 && Output(run,"readOutput")["value"].Number == 1 &&
                Output(run, "flash")["value"].Number == 2.5 && Output(run, "second")["value"].Number == 2.5, "typed outputs");
            Check(item.Traces.Length == 3 && run.Operations!.TakeLast(2).Select(o => o.Operation).SequenceEqual(["disable","readOutput"]),
                "actual waveforms and cleanup");
            foreach (var (step,hz,peak) in new[] { ("wave",1000,1d), ("nextWave",2000,.5), ("offWave",2000,0d) })
            {
                var samples = item.Traces.Single(t => t.Samples.Max() == peak).Samples;
                Check(samples.Length == 200 && samples.Select((s,i) => Math.Abs(s - peak * Math.Sin(Math.Tau * hz * i * 25e-6))).Max() < 1e-6 &&
                    samples.Max()-samples.Min() == peak*2 && Output(run,step)["value"].Number == peak, "sine vs sampled amplitude " + step);
            }
        }
        Console.WriteLine("One Visual/5 package · two custom types + alternate implementation + standard scope · desktop and headless A/B · verified raw samples");
        var fault = wiring with { Schema = 2, Mappings = [wiring.Mappings[0] with { Connection = new("uart", Fault:"stuckon") }] };
        var failed = await package.WithStations(fault).RunAsync(root, [new("A","bad1"),new("B","bad2")], default);
        Check(failed.Results.All(r => r.State != TestRunState.Completed) &&
            failed.Results.Sum(r => r.Operations!.Count(op => op.Operation == "enable")) == 1, "no handoff after failed shutdown");
        var store = DeviceExtensionStore.Local;
        foreach (var device in new[] { fy, lamp, alt })
            store.Update(c => c.Disable(device.Digest).Remove(device.Digest));
        Check(RunPackage.Open(path).Visual?.Schema == 5, "can read without driver installation");
        Reject(() => store.Read().Authorize(fy, DeviceAudience.Runner));
        foreach (var output in new[] { "desktop", "headless" })
        {
            string storage = Path.Combine(root, output);
            await VisualChecks.VerifyBatch(storage);
            using var data = new PortableData(Directory.EnumerateFiles(storage, "*.atedata", SearchOption.AllDirectories).Single());
            foreach (var station in data.Stations)
            {
                var flash = station.Series.Single(s => s.Key == "item/flash");
                Check(flash.Unit == "Hz" && data.Load(flash)[0] == 2.5 && station.Series.Count(s => s.Count == 200) >= 3,
                    "offline scalar and waveforms without a driver installation");
            }
        }
        Console.WriteLine("Faulted handover rejected · disconnected history verified after removing all three drivers");
    }
}
