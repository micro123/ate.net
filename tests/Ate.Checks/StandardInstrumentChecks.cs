using Ate;
using Ate.Devices;
using Ate.Scripts;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class StationChecks
{
    private static TestValue Settings(DeviceDomain domain, params (string Path, string Value)[] changes)
    {
        var fields = changes.ToDictionary(x => x.Path, x => x.Value);
        var form = domain.Primitives[0].Form!;
        Check(fields.Keys.All(key => form.Fields.Any(f => f.Path == key)), "known test settings");
        return form.Build(f => fields.TryGetValue(f.Path, out var text) ? f.Parse(text) : f.Default);
    }

    private static IReadOnlyDictionary<string, TestValue> Output(TestRunResult run, string id) =>
        run.Steps.Single(s => s.Outputs.GetValueOrDefault("node")?.Text == id).Outputs;

    private static async Task RejectDriver(string root, DeviceDomain domain, string original, string replacement)
    {
        var draft = DriverDraft.New(domain);
        var script = draft.Source.Replace(original, replacement);
        Check(script != draft.Source, original);
        var bad = await new DriverProbe(draft with { Source = script }).RunAsync(Path.Combine(root, "bad"), false, default);
        Check(!bad.Passed && bad.Isolated && bad.Result?.State == TestRunState.Error,
            domain.Title + " accepted a different operation or result " + bad.Log);
    }

    internal static async Task StandardInstruments(string root)
    {
        var project = InstrumentExamples.Circuit();
        VisualRun.Check(project);
        var package = RunPackage.Publish(root, project);
        Check(RunPackage.Open(package).FormatName == "ATE.NET/Visual/4", "minimum version");
        var body = File.ReadAllText(package);
        Reject(() => RunPackage.FromSnapshot(System.Text.Encoding.UTF8.GetBytes(body.Replace("\"MinimumRunner\":4", "\"MinimumRunner\":3"))));
        Reject(() => VisualRun.Check(project with { Schema = 3 }));
        var scope = StandardDomains.Scope;
        VisualProject Change(string id, Func<Block, Block> edit) => project with
            { Blocks = project.Blocks.Select(b => b.Id == id ? edit(b) : b).ToArray() };
        foreach (var (key, value) in new[] { ("timebase.count", "257"), ("timebase.interval", "0"),
            ("channel", "CH3"), ("timebase.count", "8.5"), ("coupling", "other") })
            Reject(() => Settings(scope, (key, value)));
        Reject(() => Settings(StandardDomains.Matrix, ("route.row", "0")));
        Reject(() => Settings(StandardDomains.Contact, ("closed", "1")));
        var invalid = scope.Primitives[0].Form!.Default;
        foreach (var settings in new TestValue?[] { null, TestValue.Numeric(0), TestValue.Record(invalid.Fields.Take(1)),
            TestValue.Record(invalid.Fields.Append(new("extra", TestValue.Bool(true)))),
            TestValue.Record(invalid.Fields.ToDictionary(p => p.Key, p => p.Key == "timebase" ?
                TestValue.Record(new Dictionary<string, TestValue> { ["count"] = TestValue.Numeric(100, "count"),
                    ["interval"] = TestValue.Numeric(250, "ms") }) : p.Value)) })
            Reject(() => VisualRun.Check(Change("wave", b => b with { Settings = settings })));
        Reject(() => VisualRun.Check(Change("checkV", b => b with { Settings = invalid })));
        Reject(() => VisualRun.Check(Change("wave", b => b with { Action = b.Action! with { Wave = false } })));
        Reject(() => VisualRun.Check(Change("rms", b => b with { Input = "voltage" })));
        Reject(() => VisualRun.Check(Change("checkRms", b => b with { Input = "wave" })));
        foreach (var domain in StandardDomains.All.Concat(FrameDomains.All))
        foreach (var method in domain.Primitives)
        {
            var draft = DriverDraft.New(domain) with { Method = method.Method.Name, Input = method.Default, Settings = method.Form?.Default };
            var derived = DeviceAuthor.FromDraft(draft);
            VisualRun.Check(derived);
            Check(derived.Blocks[0].Settings?.Equals(draft.Settings) ?? draft.Settings == null, "draft form");
        }
        var run = (await RunPackage.Open(package).WithStations(DeviceStations("uart", ["A"], role:"source"))
            .RunAsync(root, [new("A", "ohm")], default)).Results.Single();
        Check(run.State == TestRunState.Completed && run.EvidenceComplete && run.Verdict == TestVerdict.Pass,
            "standard instrument circuit " + string.Join(" ", run.Errors));
        Check(run.Steps.Any(s => s.Outputs.GetValueOrDefault("wave")?.Kind == TestValueKind.Artifact), "scope wave artifact");
        Check(run.Operations!.TakeLast(8).Select(o => o.Operation).SequenceEqual(
            ["disableOutput", "readCurrent", "openAll", "readRoute", "openRelay", "readRelay", "stopControl", "readTemperature"]),
            "instrument cleanup and readback");
        var saved = await new RunArchive(root).ReadAsync(new(run.CampaignId!.Value, run.StationRunId));
        Check(saved.IntegrityVerified && saved.Traces.Length == 1 && saved.Traces[0].Samples.Length == 200 &&
            saved.Traces[0].Channel == "CH1" && saved.Traces[0].Unit == "V", "scope archive");
        Check(saved.Snapshot!.Schema == 4, "new instrument schema");
        Check(Output(run, "address")["value"].Number == 101 && Output(run, "temperature")["value"].Number == 35 &&
            Output(run, "voltage")["value"].Number == 5 && Output(run, "current")["value"].Number == .5 &&
            Output(run, "power")["deviceReading"].Fields["reading"].Fields["watts"].Number == 2.5 &&
            Output(run, "wave")["deviceArguments"].Equals(invalid), "reported values");
        var trace = saved.Traces[0];
        Check(Ate.Outputs.OutputCatalog.For(project).Any(p => p.Instance == "wave" && p.Output == "wave"),
            "scope declared as raw channel");
        _ = Ate.Outputs.VisualOutputs.History(saved);
        _ = MeasurementBook.Read(saved);
        Check(trace.Samples.Max() == 5.02 && trace.Samples.Min() == 4.98 &&
            trace.Period == .00025 && Math.Abs(Output(run, "rms")["value"].Number - Math.Sqrt(trace.Samples.Average(x => x*x))) < 1e-10,
            "archived vs observed");
        var keyRun = new RunKey(run.CampaignId.Value, run.StationRunId);
        string raw = Path.Combine(root, keyRun.Batch.ToString("N"), "data", "content", $"{trace.Source:N}.bin");
        var bytes = File.ReadAllBytes(raw);
        bytes[0] ^= 1;
        File.WriteAllBytes(raw, bytes);
        Check(await new RunArchive(root).ReadAsync(keyRun) is { IntegrityVerified:false, Traces.Length:0 }, "wave bytes altered");
        File.Delete(raw);
        Check(await new RunArchive(root).ReadAsync(keyRun) is { IntegrityVerified:false, Traces.Length:0 }, "missing wave");
        Console.WriteLine("Current source, relay, matrix, meters, analyzer, scope and thermostat · structured arguments · wave archive · trusted shutdown");
        var shared = await DeviceRunner("Ate.Runner.Headless", package, DeviceStations("uart", ["S1", "S2"], shared:true, role:"scope"),
            Path.Combine(root, "shared-scope"));
        Check(shared.All(x => x is { IntegrityVerified:true, Traces.Length:1 } && x.Run.Verdict == TestVerdict.Pass) &&
            shared.Select(x => Output(x.Run, "wave")["identity"].Text).Distinct().Count() == 1 &&
            shared.Select(x => x.Traces.Single().Source).Distinct().Count() == 2, "shared scope per-run attachments");
        var single = new StationProfile(["A"], StationMode.Batch, 1, []);
        async Task<TestRunResult> Run(VisualProject p) =>
            (await VisualRun.Execute(root, p, [new("A","single")], default)).Results.Single();
        var ac = Change("wave", b => b with { Settings = Settings(scope, ("channel","CH2"), ("coupling","AC"),
            ("timebase.count","256"), ("timebase.interval","250")) });
        int cleanup = Array.FindIndex(ac.Blocks, b => b.Id == "shutdown");
        var measured = await Run(ac with { Blocks = [..ac.Blocks[..cleanup],
            new("peak", BlockKind.Spectrum, "频谱", Input:"wave", Unit:"Hz"),
            new("mean", BlockKind.Mean, "均值", Input:"wave", Unit:"V"), ..ac.Blocks[cleanup..]] });
        Check(measured is { State: TestRunState.Completed, Verdict:TestVerdict.Fail, EvidenceComplete:true } &&
            Output(measured, "ripple")["value"].Number == .02 && Output(measured, "peak")["value"].Number == 93.75 &&
            Math.Abs(Output(measured, "mean")["value"].Number) < .001, "AC on divider, FFT and mean " + string.Join(" ", measured.Errors));
        var savedAc = await new RunArchive(root).ReadAsync(new(measured.CampaignId!.Value, measured.StationRunId));
        Check(savedAc is { IntegrityVerified:true, Traces:[{ Channel:"CH2", Samples.Length:256 }] }, "channel two evidence");
        foreach (var altered in new[] {
            Change("route", b => b with { Settings = Settings(StandardDomains.Matrix, ("route.column","2")) }),
            Change("close", b => b with { Settings = Settings(StandardDomains.Contact, ("closed","false")) }),
            Change("enable", b => b with { Disabled = true }) })
        {
            var disconnected = await Run(altered);
            Check(disconnected.Verdict == TestVerdict.Fail && Output(disconnected, "voltage")["value"].Number == 0 &&
                Output(disconnected, "ripple")["value"].Number == 0, "no synthetic supply on open contacts");
        }
        var inactive = project with { Blocks = project.Blocks.Where(b => b.Device != "source").ToArray() };
        Reject(() => DeviceExecution.Prepare(inactive, StationPlan.For(inactive), [new("A", "invalid")]));
        using var cancel = new CancellationTokenSource();
        var stopped = (await RunPackage.Open(package).WithStations(single).RunAsync(root, [new("A","stop")], cancel.Token,
            reading:e => { if (!e.Before && e.Block.Id == "enable") cancel.Cancel(); })).Results.Single();
        Check(stopped.State == TestRunState.Cancelled && stopped.Operations!.TakeLast(8).Select(o => o.Operation)
            .SequenceEqual(run.Operations!.TakeLast(8).Select(o => o.Operation)), "cancel with four active roles");
        foreach (string role in new[] { "source", "relay", "matrix", "oven" })
        {
            var failed = (await RunPackage.Open(package).WithStations(DeviceStations("uart", ["A"], fault:"stuckon",role:role))
                .RunAsync(root, [new("A", "fail")], default)).Results.Single();
            Check(failed.State == TestRunState.Error && failed.Operations!.Any(o => o.Role == role && o.Operation.StartsWith("read")),
                "shutdown verification " + role);
        }
        await RejectDriver(root, scope, "samples.map(Number)", "samples.map(() => 1)");
        await RejectDriver(root, scope, "[channel, timebase", "[\"CH2\", timebase");
        await RejectDriver(root, StandardDomains.Matrix, "route.column", "(route.column + 1)");
        await RejectDriver(root, StandardDomains.Power, "{voltage, current, watts}", "{voltage, current:42, watts}");
        Console.WriteLine("Shared scope, CH2 AC, FFT, wrong routes, open contacts, cancellation, stuck devices and altered evidence verified");
    }

    internal static async Task FrameProtocols(string root)
    {
        var project = InstrumentExamples.Frames();
        VisualRun.Check(project);
        var package = RunPackage.Publish(root, project);
        var profile = new StationProfile(["A"], StationMode.Batch, 1, []);
        var run = (await RunPackage.Open(package).WithStations(profile).RunAsync(root, [new("A","frames")], default)).Results.Single();
        Check(run.State == TestRunState.Completed && run.Verdict == TestVerdict.Pass && run.EvidenceComplete, "protocol run");
        Check(Output(run, "rtu")["deviceReading"].Fields["registers"].Items.Select(x => x.Number).SequenceEqual([1000d, 1001d]) &&
            Output(run, "frame")["deviceReading"].Fields["data"].Items[7].Number == 135, "full frame evidence");
        Reject(() => Settings(FrameDomains.Tcp, ("address", "14"), ("count", "3")));
        Reject(() => Settings(FrameDomains.Can, ("offset", "8")));
        Reject(() => RunPackage.Open(package).WithStations(DeviceStations("tcp", ["A"], role:"can")));
        var tcp = project.Blocks[1];
        var extended = project with { Blocks = [..project.Blocks, tcp with { Id = "extra",
            Settings = Settings(FrameDomains.Tcp, ("unit","4"), ("address","8"), ("count","8")) }] };
        var replay = (await VisualRun.Execute(root, extended, [new("A","two-reads")], default)).Results.Single();
        Check(replay.Verdict == TestVerdict.Pass && Output(replay,"extra")["deviceReading"].Fields["registers"].Items.Last().Number == 4015,
            "transaction sequence " + string.Join(" ", replay.Errors));
        foreach (var host in new[] { "Ate.Runner", "Ate.Runner.Headless" })
        {
            var record = (await DeviceRunner(host, package, profile, Path.Combine(root, host))).Single();
            Check(record.Run.Verdict == TestVerdict.Pass && record.IntegrityVerified, "protocols on " + host);
        }
        await RejectDriver(root, FrameDomains.Tcp, "0, address, 0, count", "0, address + 1, 0, count");
        await RejectDriver(root, FrameDomains.Rtu, "registers[0], registers", "registers[0], registers:[0]");
        await RejectDriver(root, FrameDomains.Can, "identifier, data}", "identifier, data:[]}");
        await RejectDriver(root, FrameDomains.Sensor, "/ 1000", "/ 100");
        foreach (var role in project.DeviceRoles!)
        foreach (var fault in FrameDomains.All.Single(d => d.Contract.Identity == role.Driver.Interface).Faults.Skip(1))
        {
            var draft = DriverDraft.New(FrameDomains.All.Single(d => d.Contract.Identity == role.Driver.Interface))
                with { Link = role.Link with { TimeoutMs = 250, Fault = fault } };
            var bad = await new DriverProbe(draft).RunAsync(Path.Combine(root, "faults"), false, default);
            Check(!bad.Passed && bad.Isolated && bad.Result?.State == TestRunState.Error, role.Id + " fault " + fault + bad.Log);
        }
        Console.WriteLine("Modbus RTU/TCP, CAN memory frames and custom UART frames · wrong address, length, CRC, transaction and checksum rejected");
    }
}
