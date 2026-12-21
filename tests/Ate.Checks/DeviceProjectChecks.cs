using System.Diagnostics;
using System.Text;
using Ate;
using Ate.Devices;
using Ate.Power;
using Ate.Runner;
using Ate.Scripts;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class StationChecks
{
    internal static StationProfile DeviceStations(string transport, string[] ids, bool shared = false,
        bool independent = false, string fault = "none", string role = "supply")
    {
        InstrumentMapping Map(string name, string[] stations) => new(role, name, InstrumentAccess.Exclusive, 1,
            stations.ToDictionary(id => id, _ => 1))
            { Connection = new(transport, Terminator: transport == "uart" ? "crlf" : "lf", Fault: fault) };
        return new(ids, independent ? StationMode.Independent : StationMode.Batch, ids.Length,
            shared ? [Map("shared", ids)] : ids.Select(id => Map("rail-" + id, [id])).ToArray(), 2);
    }

    internal static async Task<ArchivedRun[]> DeviceRunner(string program, string package, StationProfile profile,
        string storage, int expectedExit = 0, string? executable = null)
    {
        var wiring = storage + ".atestations";
        profile.Save(wiring);
        async Task Invoke(IEnumerable<string> arguments)
        {
            var info = new ProcessStartInfo(executable ?? Binary(program)) { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true, RedirectStandardOutput = true, StandardErrorEncoding = Encoding.UTF8,
                ArgumentList = { "--stations", wiring, "--run", package, storage } };
            foreach (var argument in arguments) info.ArgumentList.Add(argument);
            using var child = Process.Start(info)!;
            var output = child.StandardOutput.ReadToEndAsync();
            var error = child.StandardError.ReadToEndAsync();
            try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90)); }
            finally { if (!child.HasExited) { child.Kill(true); await child.WaitForExitAsync(); } }
            Check(child.ExitCode == expectedExit, $"{program} {child.ExitCode} {await error} {await output}");
        }
        if (profile.Mode == StationMode.Independent)
        {
            foreach (string station in profile.Stations) await Invoke(["--station", station, "SN-" + station]);
        }
        else await Invoke(profile.Stations.Select(station => "SN-" + station));
        var archive = new RunArchive(storage);
        var index = await archive.SearchAsync("");
        Check(index.Unavailable == 0 && index.Rows.Length == profile.Stations.Length, program + " archive count");
        var records = new List<ArchivedRun>();
        var installed = RunPackage.Open(package).WithStations(profile);
        foreach (var row in index.Rows)
        {
            var saved = await archive.ReadAsync(row.Key);
            Check(saved.ReportVerified && saved.IntegrityVerified && saved.Run.Simulation &&
                saved.Snapshot?.Schema == installed.Visual!.Schema && saved.Snapshot?.Digest() == installed.Digest &&
                saved.Run.Inputs["stationProfileHash"].Text == installed.Stations.Digest,
                "device package, station profile, report and archive integrity");
            records.Add(saved);
        }
        return [..records];
    }

    internal static async Task DeviceProject(string root)
    {
        Directory.CreateDirectory(root);
        var settings = BenchSettings.Default();
        var project = SimulationRuntime.FromBench(BenchSettings.Open(settings.Save()));
        var path = Path.Combine(root, "source.atevis");
        project.Save(path);
        var reopened = VisualProject.Read(path);
        Check(project.Digest() == reopened.Digest() && reopened.Schema == 3, "device roundtrip");
        var package = RunPackage.Publish(root, reopened);
        var loaded = RunPackage.Open(package, out var original);
        Check(loaded.UsesWorker && loaded.Digest == project.Digest() && loaded.FormatName == "ATE.NET/Visual/3" &&
            Encoding.UTF8.GetString(original).Contains("\"MinimumRunner\":3"), "device envelope");
        var tcp = DeviceStations("tcp", ["A"]);
        var uart = DeviceStations("uart", ["L", "R"], shared: true);
        var units = new StationInput[] { new("A", "U1") };
        var local = await loaded.WithStations(tcp).RunAsync(root, units, default);
        static void VerifySource(TestRunResult run, string transport, TestVerdict verdict = TestVerdict.Pass)
        {
            Check(run.Simulation && run.State == TestRunState.Completed && run.Verdict == verdict && run.EvidenceComplete,
                $"{run.State} {run.Verdict} {string.Join(" ", run.Errors)}");
            var steps = run.Steps.Where(s => s.Outputs.ContainsKey("driver")).ToArray();
            Check(steps.Length == 4 && steps.All(s => s.Outputs["transport"].Text == transport &&
                s.Outputs["driverDigest"].Text!.Length == 64 && s.Outputs["identity"].Text!.StartsWith("sim-dc:")) &&
                steps[2].Outputs["value"].Number == 4.99, "device evidence");
            Check(run.Operations!.Select(o => o.Operation).SequenceEqual(["setVoltage", "enableOutput", "readback",
                "disableOutput", "disableOutput", "readback"]) &&
                run.CleanupDurability is [{ Intent: not null, Retirement: not null, UndurableCleanup: false }], "registered off and independent readback");
        }
        VerifySource(local.Results.Single(), "tcp");
        var desktop = await DeviceRunner("Ate.Runner", package, tcp, Path.Combine(root, "desktop"));
        var headless = await DeviceRunner("Ate.Runner.Headless", package, uart, Path.Combine(root, "headless"));
        VerifySource(desktop.Single().Run, "tcp");
        foreach (var run in headless) VerifySource(run.Run, "uart");
        Check(headless.Select(s => s.Run.Steps.First().Outputs["identity"].Text).Distinct().Count() == 1 &&
            headless.Append(desktop.Single()).All(r => r.Snapshot!.Digest() == loaded.Digest) &&
            File.ReadAllBytes(package).SequenceEqual(original), "one physical session per resource and identical package");
        Console.WriteLine("One frozen device package · desktop TCP ×1 · headless shared UART ×2 · 4.99 V · archived and verified");

        var tight = SimulationRuntime.FromBench(settings with { Driver = "C#", Tolerance = .001 });
        var managed = RunPackage.Open(RunPackage.Publish(root, tight)).WithStations(tcp);
        Check(!managed.UsesWorker, "managed source without worker");
        VerifySource((await managed.RunAsync(root, units, default)).Results.Single(), "tcp", TestVerdict.Fail);
        Check(VirtualLease.InUse == 0 && BenchReservation.InUse == 0, "released resources");
        Console.WriteLine("C# source · measured failure retained with verified shutdown");
        await DeviceAdmission(root, loaded, original, project);
        await DeviceLimits(root, loaded, managed);
        await DeviceCompetition(root, managed);
        await DeviceFailures(root, loaded);
        Check(VirtualLease.InUse == 0 && BenchReservation.InUse == 0, "retired every device lease");
    }

    private static async Task DeviceAdmission(string root, RunPackage package, byte[] bytes, VisualProject project)
    {
        var role = project.DeviceRoles!.Single();
        var driver = role.Driver;
        var profile = DeviceStations("tcp", ["A"]);
        var units = new StationInput[] { new("A", "UNIQUE") };
        var wire = profile.Mappings.Single();
        foreach (var invalid in new[]
        {
            wire with { Capacity = 2 }, wire with { Access = InstrumentAccess.Channels },
            wire with { Connection = new("serial") }, wire with { Connection = new("tcp", Fault: "custom") },
            wire with { Role = "other" }, wire with { Connection = new("tcp", Terminator:"raw") }
        })
            Reject(() => package.WithStations(profile with { Mappings = [invalid] }));
        Reject(() => package.WithStations(profile with { Schema = 1 }));
        Reject(() => package.WithStations(DeviceStations("tcp", ["L", "R"]) with
        {
            Mappings = [wire with { Resource = "Source", Ports = new() { ["L"] = 1 } },
                wire with { Resource = "SOURCE", Ports = new() { ["R"] = 1 }, Connection = new("uart") }]
        }));
        foreach (var invalid in new[]
        {
            driver with { Source = driver.Source + " " },
            (driver with { Interface = driver.Interface with { Version = 2 } }).Seal(),
            (driver with { Extension = new("missing", 1) }).Seal(),
            (driver with { Service = driver.Service! with { Alias = "transport" } }).Seal(),
            (driver with { Source = "module.exports = {" }).Seal()
        })
            Reject(() => VisualRun.Check(project with { DeviceRoles = [role with { Driver = invalid }] }));
        foreach (var bad in new[] { project.Blocks[0] with { Unit = "A" }, project.Blocks[0] with { Value = 31 },
            project.Blocks[0] with { Action = new("custom") }, project.Blocks[0] with { Device = "missing" } })
            Reject(() => VisualRun.Check(project with { Blocks = [bad, ..project.Blocks.Skip(1)] }));
        var body = Encoding.UTF8.GetString(bytes);
        foreach (string changed in new[] { body.Replace("Visual/3", "Visual/2"), body.Replace("\"MinimumRunner\":3", "\"MinimumRunner\":2"),
            body.Replace("MEAS:VOLT?", "MEAS:CURR?"), body.Replace("\"Transport\":\"tcp\"", "\"Transport\":\"uart\"") })
            Reject(() => RunPackage.FromSnapshot(Encoding.UTF8.GetBytes(changed)));

        var custom = (driver with { Source = driver.Source + "\n// local change", Id = "approval-test" }).Seal();
        var untrusted = project with { DeviceRoles = [role with { Driver = custom }] };
        var file = RunPackage.Publish(root, untrusted);
        var candidate = RunPackage.Open(file, out var frozen).WithStations(profile);
        var storage = Path.Combine(root, "denied");
        using (var instance = new RunnerInstance(storage))
        {
            var ledger = new RunnerLedger(instance);
            bool admitted = false;
            try
            {
                await ledger.Execute(Guid.NewGuid(), candidate, frozen, units, [], default, admitted: _ => admitted = true);
                throw new Exception("unapproved package ran");
            }
            catch (InvalidDataException e) when (e.Message.Contains("授权")) { }
            try { await VisualRun.Execute(storage, untrusted, units, default); throw new Exception("unapproved debug ran"); }
            catch (InvalidDataException e) when (e.Message.Contains("授权")) { }
            Check(!admitted && !ledger.Blocked && !ledger.HasPending && !Directory.Exists(storage), "rejected before admission");
        }
        var protectedPath = RunPackage.Publish(root, project with { Operator = project.Operator with { Unique = true } });
        var broken = RunPackage.Open(protectedPath, out var image).WithStations(DeviceStations("tcp", ["A"], fault:"identity"));
        storage = Path.Combine(root, "interrupted");
        Guid batch = default;
        using (var instance = new RunnerInstance(storage))
        {
            var ledger = new RunnerLedger(instance);
            try
            {
                await ledger.Execute(Guid.NewGuid(), broken, image, units, [], default, admitted: id => batch = id);
                throw new Exception("unknown device was accepted");
            }
            catch (Exception) when (ledger.Blocked) { }
            Check(batch != default && ledger.Holds[batch].Contains("未登记运行号") && ledger.HasPending, "interrupted before submission");
        }
        using (var instance = new RunnerInstance(storage))
        {
            var ledger = new RunnerLedger(instance);
            await ledger.Recover(new RunnerBench(action => action(), storage, ledger));
            Check(ledger.Holds[batch].Contains("未登记运行号"), "missing station survives restart");
            ledger.MarkInterrupted(batch, "模拟器身份不符，保留原始准入记录");
            Check(!ledger.HasPending && File.Exists(Path.Combine(instance.State, "interrupted", batch.ToString("N"), "original.json")),
                "manual disposition");
        }
        using (var instance = new RunnerInstance(storage))
        {
            var ledger = new RunnerLedger(instance);
            await ledger.Recover(new RunnerBench(action => action(), storage, ledger));
            try { await ledger.Execute(Guid.NewGuid(), broken.WithStations(profile), image, units, [], default); throw new Exception("serial reused"); }
            catch (ArgumentException) { }
            Check(!ledger.HasPending && !ledger.Blocked, "serial retained after disposition");
        }
        Console.WriteLine("Version, wiring, tamper, authority, post-admission interruption and restart checks passed");
    }

    private static async Task DeviceLimits(string root, RunPackage script, RunPackage managed)
    {
        string[] ids = Enumerable.Range(1, BenchReservation.WorkerLimit + 1).Select(n => "S" + n).ToArray();
        var large = script.WithStations(DeviceStations("uart", ids));
        var stations = ids.Select(id => new StationInput(id, "SN" + id)).ToArray();
        async Task Rejected(RunPackage plan, StationInput[] selected, string reason)
        {
            bool admitted = false;
            try { await plan.RunAsync(root, selected, default, admitted: () => { admitted = true; throw new Exception("unexpected admission"); }); }
            catch (InvalidOperationException error) when (error.Message.Contains(reason)) { return; }
            throw new Exception($"capacity not checked, admitted={admitted}");
        }
        await Rejected(large, stations, "容量");
        using (var shared = new BenchReservation(script.WithStations(DeviceStations("tcp", ids, shared:true)).Stations, stations))
            Check(BenchReservation.InUse == 1, "shared devices counted once");
        var source = managed.Visual!;
        var role = source.DeviceRoles![0];
        var extra = role with { Id = "other" };
        var big = source with { DeviceRoles = [role, extra], Blocks = [..source.Blocks,
            source.Blocks[0] with { Id = "otherSet", Device = extra.Id }] };
        var names = Enumerable.Range(0, BenchReservation.DeviceLimit / 2 + 1).Select(i => "A" + i).ToArray();
        var many = RunPackage.Open(RunPackage.Publish(root, big)).WithStations(new(names, StationMode.Batch, 2, []));
        await Rejected(many, names.Select(id => new StationInput(id, id)).ToArray(), "容量");
        var mixed = source with
        {
            Devices = [new("meter", "电压表", "CH1", "MEAS:VOLT?", Port:"VOUT", Resource:"Y")],
            Blocks = [..source.Blocks, new("legacy", BlockKind.Read, "旧仪器", Device:"meter", Unit:"V")]
        };
        var pair = RunPackage.Open(RunPackage.Publish(root, mixed));
        static StationProfile Cross(string first, string second) => new(["A"], StationMode.Batch, 1,
            [new("supply", first, InstrumentAccess.Exclusive, 1, new() { ["A"] = 1 }),
             new("meter", second, InstrumentAccess.Exclusive, 1, new() { ["A"] = 1 })]);
        StationInput[] selected = [new("A", "one")];
        using (var reservation = new BenchReservation(pair.WithStations(Cross("X", "Y")).Stations, selected))
            await Rejected(pair.WithStations(Cross("y", "x")), selected, "资源租约");
        Check(BenchReservation.InUse == 0, "capacity refusal leaked a reservation");
        Console.WriteLine("Pre-admission device and worker budgets, shared resource deduplication and mixed lease ordering passed");
    }

    private static async Task DeviceCompetition(string root, RunPackage package)
    {
        var inputs = new StationInput[] { new("L", "LL"), new("R", "RR"), new("C", "CC") };
        var profile = DeviceStations("uart", ["L", "R", "C"], independent:true);
        profile.Mappings[0] = profile.Mappings[0] with { Resource = "SHARED" };
        profile.Mappings[1] = profile.Mappings[1] with { Resource = "shared" };
        var plan = package.WithStations(profile);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var left = Task.Run(() => plan.RunAsync(root, [inputs[0]], default, reading: e =>
        {
            if (!e.Before && e.Block.Id == "on")
            {
                held.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(25))) throw new TimeoutException();
            }
        }));
        await held.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var right = plan.RunAsync(root, [inputs[1]], default, reading: _ => started.TrySetResult());
        try
        {
            var other = await plan.RunAsync(root, [inputs[2]], default).WaitAsync(TimeSpan.FromSeconds(15));
            Check(other.Results.Single().State == TestRunState.Completed && !started.Task.IsCompleted && !right.IsCompleted,
                "independent resources progress while case-insensitive duplicate waits");
        }
        finally { release.Set(); }
        var both = await Task.WhenAll(left, right).WaitAsync(TimeSpan.FromSeconds(25));
        Check(started.Task.IsCompleted && both.All(b => b.Results.Single().State == TestRunState.Completed), "same-resource independent runs retired");
        Console.WriteLine("Three independent jobs · shared resource serialized across hosts · unrelated station progressed");
    }

    private static async Task DeviceFailures(string root, RunPackage package)
    {
        foreach (string fault in new[] { "stuckon", "lostenable", "malformed", "cancel" })
        {
            using var stop = new CancellationTokenSource();
            var plan = package.WithStations(DeviceStations("uart", ["A"], fault: fault == "cancel" ? "none" : fault));
            var batch = await plan.RunAsync(root, [new("A", fault)], stop.Token, reading: e =>
            {
                if (!e.Before && e.Block.Id == "on" && fault == "cancel") stop.Cancel();
            });
            var run = batch.Results.Single();
            Check(run.State == (fault == "cancel" ? TestRunState.Cancelled : TestRunState.Error) &&
                run.Operations!.Count(o => o.Operation == "enableOutput") == 1 &&
                run.CleanupDurability is [{ UndurableCleanup: false }], "fault " + fault + " " + run.State + " " + string.Join(" ", run.Errors));
            if (fault == "cancel")
                Check(run.Operations!.TakeLast(2).Select(o => o.Operation).SequenceEqual(["disableOutput", "readback"]),
                    "cancellation followed by independent off and readback");
        }
        Console.WriteLine("Lost command, bad readback, failed shutdown and cancellation · no replays or false completion");
    }
}
