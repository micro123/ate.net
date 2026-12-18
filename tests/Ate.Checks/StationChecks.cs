using System.Text.Json;
using Ate;
using Ate.Scripts;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class StationChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is ArgumentException or InvalidDataException or InvalidOperationException or JsonException) { return; }
        throw new InvalidOperationException("Expected rejection");
    }

    private static InstrumentMapping Mapping(string role, InstrumentAccess access, params (string Id, int Channel)[] ports) =>
        new(role, "DAQ", access, 8, ports.ToDictionary(p => p.Id, p => p.Channel));
    private static StationProfile Profile(InstrumentAccess access = InstrumentAccess.Channels) =>
        new(["S02", "S01"], StationMode.Batch, 2, [Mapping("meter", access, ("S01", 7), ("S02", 2))]);

    private static VisualProject Project() => new("Switching",
    [
        new("read", BlockKind.Read, "读电压", Unit:"V", Device:"meter"),
        new("voltage", BlockKind.Check, "电压", Input:"read", Low:4.9, High:5.1, Unit:"V"),
        new("wave", BlockKind.Capture, "采集", Value:1, Unit:"V")
    ])
    {
        Devices = [new("meter","电压表","CH1", SimDriver.ChannelCommand("电压表"), Port:"VOUT", Resource:"Local")
            { Link = new(Response:"通道,数值,单位") }]
    };

    public static void Run(string root, string output, string[] args)
    {
        Directory.CreateDirectory(root);
        Engine(root).GetAwaiter().GetResult();
        Sessions(root);
        Desktop(root, output, args);
        if (args.Contains("--sample"))
        {
            var sample = RunPackage.Publish(root, Ate.Outputs.ViewExamples.LoadSweep());
            File.Copy(sample, Path.Combine(output, Path.GetFileName(sample)), true);
        }
        Console.WriteLine("Dynamic profiles, station scheduling, resource leases, script routes and archive checks passed");
    }

    private static async Task Engine(string root)
    {
        var profile = Profile();
        string path = Path.Combine(root, "bench.atestations");
        profile.Save(path);
        var loaded = StationProfile.Read(path);
        var project = Project();
        string file = RunPackage.Publish(root, project);
        var package = RunPackage.Open(file);
        var bound = package.WithStations(loaded);
        Check(package.Digest == bound.Digest && package.Stations.Ids.SequenceEqual(["A","B","C","D"]), "program reuse");
        var plan = bound.Stations;
        loaded.Stations[0] = "HACK";
        loaded.Mappings[0].Ports["S02"] = 1;
        Check(plan.Ids.SequenceEqual(["S02","S01"]) && plan.Port("S02","meter")!.Channel == "CH2", "frozen station wiring");
        var shortForm = project.Devices.Single() with { Command = SimDriver.Command("电压表") };
        var exchange = SimDriver.Exchange(plan.Port("S01","meter")!.Bind(shortForm), 5.01);
        Check(exchange.Request.Contains("(@7)") && exchange.Response.StartsWith("CH7,") && exchange.Value == 5.01,
            "both request and response select the wired input");
        var split = package.WithStations(profile with
        {
            Mappings = [Mapping("meter", InstrumentAccess.Channels, ("S01",1)),
                Mapping("meter", InstrumentAccess.Channels, ("S02",1)) with { Resource = "DAQ-B" }]
        }).Stations;
        Check(split.Port("S01","meter")!.Resource == "DAQ" && split.Port("S02","meter")!.Resource == "DAQ-B",
            "same role and channel on different instruments");
        foreach (var bad in new[] { profile with { Stations = ["A","a"] }, profile with { Stations = ["../x"] },
            profile with { Stations = ["CON","B"] }, profile with { Mode = (StationMode)42 },
            profile with { MaxParallel = 0 }, profile with { MaxParallel = 3 }, profile with { Stations = [] },
            profile with { Mappings = [Mapping("meter", InstrumentAccess.Exclusive, ("S02",1))] },
            profile with { Mappings = [Mapping("meter",InstrumentAccess.Channels, ("S01",1)),
                Mapping("meter",InstrumentAccess.Channels, ("S02",1)) with { Resource = "daq" }] },
            profile with { Mappings = [profile.Mappings[0],profile.Mappings[0] with {Role="#wave",Capacity=16}] },
            profile with { Mappings = [Mapping("#wave", InstrumentAccess.Channels, ("S01",2), ("S02",1)) with { Resource="local" }] },
            profile with { Mappings = [Mapping("meter",InstrumentAccess.Channels, ("S01",2),("S02",2))] },
            profile with { Mappings = [Mapping("meter",InstrumentAccess.Channels, ("S01",9),("S02",1))] },
            profile with { Mappings = [profile.Mappings[0] with { Role = "unused" }] },
            profile with { Mappings = [profile.Mappings[0],profile.Mappings[0] with {Role="#wave",Access=InstrumentAccess.Exclusive}] } })
            Reject(() => package.WithStations(bad));
        Reject(() => bound.ValidateInputs([new("S02","One")]));
        Reject(() => bound.ValidateInputs([new("S02","One"), new("S01","one")]));
        Reject(() => bound.ValidateInputs([new("S01","One"), new("S02","two")]));
        Check(!Directory.Exists(Path.Combine(root, "runs")), "no storage during preflight");

        var inputs = new StationInput[] { new("S02","SN-002"), new("S01","SN-001") };
        var shared = package.WithStations(Profile(InstrumentAccess.Exclusive)).Stations;
        var first = shared.Port("S01","meter")!;
        using (var held = await VirtualLease.EnterAsync(first.LeaseKey, default))
        {
            using var cancel = new CancellationTokenSource();
            var waiter = VirtualLease.EnterAsync(shared.Port("S02","meter")!.LeaseKey, cancel.Token);
            Check(!waiter.IsCompleted, "exclusive instrument must serialize even different channels");
            cancel.Cancel();
            try { using var lease = await waiter; throw new InvalidOperationException("waiting cancellation"); }
            catch (OperationCanceledException) { }
        }
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var storage = Path.Combine(root, "runs");
        Task<BatchResult> running;
        using (var held = await VirtualLease.EnterAsync(plan.Port("S01","meter")!.LeaseKey, default))
        {
            running = bound.RunAsync(storage, inputs, default, reading: n =>
            {
                if (n.Station == "S02" && n.Block.Id == "read" && !n.Before) received.TrySetResult();
            });
            await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Check(!running.IsCompleted, "sibling channel progressed without unlocking held channel");
        }
        var batch = await running;
        Check(batch.Results.Count == 2 && batch.Results.All(r => r.EvidenceComplete && r.Verdict == TestVerdict.Pass), "two-channel delivery");
        foreach (var r in batch.Results)
        {
            var step = r.Steps.Single(s => s.Outputs.GetValueOrDefault("node")?.Text == "read");
            Check(step.Outputs["resource"].Text == "DAQ" && step.Outputs["channel"].Text == (r.StationId == "S01" ? "CH7" : "CH2") &&
                step.Outputs["waitMs"].Number >= 0 && r.Inputs["stationProfileHash"].Text == plan.Digest, "actual acquisition route");
            var record = await new RunArchive(storage).ReadAsync(new(batch.Id,r.StationRunId));
            Check(record.IntegrityVerified && record.Trace?.Run == r.StationRunId, "channel replay");
        }
        File.WriteAllText(Path.Combine(batch.Directory,"stations.json"),"{}");
        Check(!(await new RunArchive(storage).ReadAsync(new(batch.Id,batch.Results[0].StationRunId))).IntegrityVerified, "wiring tamper");
        var group = Enumerable.Range(1,8).Select(n => new StationInput($"S{n:00}",$"SN{n}")).ToArray();
        var big = new StationProfile(group.Select(s => s.Id).ToArray(),StationMode.Batch,3,
            [Mapping("#wave",InstrumentAccess.Channels,group.Select((s,i) => (s.Id, i+1)).ToArray())]);
        var eight = await package.WithStations(big).RunAsync(storage,group,default);
        Check(eight.Results.Count == 8 && eight.Results.All(r => r.EvidenceComplete && r.Steps.Any(s =>
            s.Outputs.GetValueOrDefault("channel")?.Text == "CH" + int.Parse(r.StationId[1..]))), "eight station acquisition");
        var independent = package.WithStations(profile with { Mode=StationMode.Independent, MaxParallel=1 });
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<BatchResult> one;
        using (await VirtualLease.EnterAsync(plan.Port("S01","meter")!.LeaseKey,default))
        {
            one = independent.RunAsync(storage,[inputs[1]],default,admitted: () => started.TrySetResult());
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Reject(() => independent.RunAsync(storage,[inputs[1]],default).GetAwaiter().GetResult());
            Reject(() => independent.RunAsync(storage,[inputs[0] with { Serial="sn-001" }],default).GetAwaiter().GetResult());
            using var stop = new CancellationTokenSource();
            bool admitted = false;
            var queued = independent.RunAsync(storage,[inputs[0]],stop.Token,admitted: () => admitted=true);
            Check(!queued.IsCompleted && !admitted, "concurrency limit");
            stop.Cancel();
            try { await queued; throw new InvalidOperationException("cancel queued station"); }
            catch (OperationCanceledException) { }
            Check(!admitted && !one.IsCompleted, "only waiting station cancelled");
        }
        var done = await one;
        var next = await independent.RunAsync(storage,[inputs[0]],default);
        Check(done.Id != next.Id && done.Results.Single().StationId == "S01" && next.Results.Single().StationId == "S02", "independent batches");
        await PortFailures(root, project, inputs);
        await Script(root, profile, inputs);
        var large = new StationProfile(Enumerable.Range(1, StationProfile.Maximum).Select(n => $"Bay_{n:000}").ToArray(),
            StationMode.Batch, 4, []);
        Check(package.WithStations(large).Stations.Ids.Length == StationProfile.Maximum, "host station capacity");
        var expanded = large with { Stations = large.Stations[..33] };
        var many = await package.WithStations(expanded).RunAsync(storage,
            expanded.Stations.Select(id => new StationInput(id, "SN-" + id)).ToArray(),default);
        Check(many.Results.Count == 33 && many.Results.All(r => r.State == TestRunState.Completed && r.EvidenceComplete),
            "one batch beyond the default host size");
        Reject(() => (large with { Stations = [..large.Stations, "extra"] }).Validate());
        Check(VirtualLease.InUse == 0 && BenchReservation.InUse == 0, "no leaked reservations");
    }

    private static async Task PortFailures(string root, VisualProject project, StationInput[] inputs)
    {
        var profile = Profile(InstrumentAccess.Exclusive) with { Mode = StationMode.Independent };
        var instrumented = project.WithDisplay(Ate.Outputs.ViewExamples.Stations(project, "voltage"));
        var console = RunPackage.Open(RunPackage.Publish(root, instrumented)).WithStations(profile);
        string store = Path.Combine(root, "exclusive");
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = 0;
        void Observe(NodeEvent e)
        {
            if (e.Before && e.Block.Id == "read" && Interlocked.Increment(ref entered) == 2) ready.TrySetResult();
        }
        // With one operation holding the meter, a different channel must also wait.
        var source = project with { Devices = [project.Devices[0] with { Link = new(DelayMs:10, TimeoutMs:1) }] };
        var onError = RunPackage.Open(RunPackage.Publish(root,source)).WithStations(profile);
        using var stop = new CancellationTokenSource();
        Task<BatchResult> other;
        using (await VirtualLease.EnterAsync("DAQ", default))
        {
            var cancelled = console.RunAsync(store, [inputs[0]], stop.Token, reading:Observe);
            other = console.RunAsync(store, [inputs[1]], default, reading:Observe);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(8));
            stop.Cancel();
            var batch = await cancelled.WaitAsync(TimeSpan.FromSeconds(8));
            Check(batch.Results.Single().State == TestRunState.Cancelled && !other.IsCompleted,
                "cancel a meter wait while the other channel is still pending");
        }
        Check((await other).Results.Single().State == TestRunState.Completed, "release the shared device");
        var failed = await onError.RunAsync(store,[inputs[0]],default);
        Check(failed.Results.Single().State != TestRunState.Completed && VirtualLease.InUse == 0,
            "driver timeout releases the instrument");
        Check((await console.RunAsync(store,[inputs[1]],default)).Results.Single().Verdict == TestVerdict.Pass,
            "next product after a driver timeout");
    }

    private static async Task Script(string root, StationProfile profile, StationInput[] inputs)
    {
        var lab = LabPlan.Blank with { Variables = [], Routes = [new("meter","read","CH1","scope","V")] };
        var source = new ScriptProject(
            "function read(cmd,arg,station,route) { return Number(route.Channel.slice(2)) * 10 + vars.stationIndex; }",
            "function evaluate(item,v) { return v; }",
            "function* flow() { yield test('read','meter.read',0,'identity','V',0,100); }",lab.Text());
        var release = new ScriptRelease("Route",1,source,source.Digest());
        string path = Path.Combine(root, "script.atepkg");
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(new RunPackage.Envelope(RunPackage.Format,release,RunPackage.Checksum(release))));
        var result = await RunPackage.Open(path).WithStations(profile with {MaxParallel=1}).RunAsync(root,inputs,default);
        foreach (var r in result.Results)
        {
            var step = r.Steps.Single(s => s.Outputs.ContainsKey("raw"));
            Check(r.EvidenceComplete && step.Outputs["raw"].Number == (r.StationId == "S02" ? 21 : 72) &&
                step.Outputs["resource"].Text == "DAQ", "script worker receives the binding and index");
        }

        var direct = new ScriptProject(
            "function exchange(cmd,arg,station,route) { return cmd == 'get' && route.Unit == 'V' ? Number(route.Channel.slice(2)) : 0; }",
            "function evaluate(item,v) { return v; }",
            "function* flow() { yield test('read','get',0,'identity','V',1,8); }");
        var legacy = new ScriptRelease("Simple",1,direct,direct.Digest());
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(new RunPackage.Envelope(RunPackage.Format,legacy,RunPackage.Checksum(legacy))));
        var single = new StationProfile(["Line-1"],StationMode.Batch,1,[Mapping("bench", InstrumentAccess.Channels, ("Line-1",5))]);
        var reading = await RunPackage.Open(path).WithStations(single).RunAsync(root,[new("Line-1","SN-1")],default);
        Check(reading.Results.Single().Steps.Single(s => s.Outputs.ContainsKey("raw")).Outputs["raw"].Number == 5,
            "simple JS driver receives direct mapping without changing exchange command");
    }
}
