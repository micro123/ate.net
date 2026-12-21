using System.Text.Json;
using Ate;
using Ate.Remote;
using Ate.Runner;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class StationChecks
{
    private static async Task<DebugState> WaitDebug(RemoteClient client, Guid id, Func<DebugState, bool> match)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        DebugState? state = null;
        while (!timeout.IsCancellationRequested)
        {
            state = (await Snapshot(client)).Debug;
            if (state?.DebugId == id && match(state)) return state;
            await Task.Delay(35);
        }
        throw new TimeoutException("Debug state " + state);
    }

    private static Task<DebugState> Signal(RemoteClient client, Lease lease, DebugState state, string method) =>
        client.Call<DebugState>(method, new DebugAction(lease.LeaseEpoch, state.DebugId, state.Pause?.PauseId));

    private static async Task<DebugState> VerifyStop(RemoteClient client, ReleaseInfo package, string station,
        double expected, string? storage = null)
    {
        var stations = await Describe(client, package);
        Check(stations.DebugStations.Contains(station), "missing debug station " + station);
        var lease = await Take(client, await Snapshot(client));
        var plan = new DebugPlan(lease.LeaseEpoch, lease.Revision, stations.StationProfileHash,
            package.PackageId, station, [new("load",1,0.5)], ["amps","meter"]);
        var request = Guid.NewGuid();
        var start = await client.Call<DebugState>("StartDebug", plan, requestId:request);
        var first = await WaitDebug(client,start.DebugId,d => d.Pause != null);
        Check(first.Pause is { Node:"load",Input:0.5 } && first.Pause.Watches["amps"] == 0.5, "conditional load");
        Check((await client.Call<DebugState>("StartDebug", plan, requestId:request)).BatchId == first.BatchId, "start once");
        var key = new RunQuery(first.BatchId, first.StationRunId!.Value);
        await Error("Archiving", () => client.Call<RunDetail>("Result",key));
        await Signal(client, lease, first, "Step");
        var read = await WaitDebug(client, first.DebugId, d => d.Pause?.Node == "meter");
        await Error("StalePause", () => Signal(client,lease,first,"Continue"));
        await Signal(client,lease,read,"Step");
        var output = await WaitDebug(client, first.DebugId, d => d.Pause?.Node == "test");
        Check(Math.Abs(output.Pause!.Input - expected) < 1e-8 &&
            Math.Abs(output.Pause.Watches["meter"] - expected) < 1e-8, "read on real target " + output.Pause.Input);
        await Signal(client, lease, output, "Continue");
        var last = await WaitDebug(client, first.DebugId, d => d.Pause != null ||
            d.Phase is "completed" or "error" or "interrupted");
        if (last.Pause != null)
        {
            Check(last.Pause is { Node:"load", Input:1 }, "third iteration");
            await Signal(client,lease,last,"Continue");
            last = await WaitDebug(client, first.DebugId, d => d.Phase is "completed" or "error" or "interrupted");
        }
        Check(last.Phase == "completed", "debug execution " + last);
        var result = await client.Call<RunDetail>("Result", key);
        Check(result.Summary is { Report:true, Integrity:true, Purpose:"LiveDebug" } && result.Summary.StationId == station &&
            result.Summary.PackageId == package.PackageId && result.Steps.Any(s =>
                s.Id == "meter" && s.Value is { } v && Math.Abs(v - expected) < 1e-8), "verified remote result");
        if (storage != null)
        {
            var local = await new RunArchive(storage).ReadAsync(new(last.BatchId, last.StationRunId!.Value));
            Check(local.Run.Purpose == TestRunPurpose.LiveDebug && local.Run.PlanVersion == package.Version &&
                local.Run.Inputs["packageId"].Text == package.PackageId &&
                !File.Exists(Path.Combine(storage,last.BatchId.ToString("N"),"operation.json")), "published debug identity");
            var rows = await new RunArchive(storage).SearchAsync(last.BatchId.ToString("N"));
            Check(rows.Rows.Length == 1 && rows.Rows.Single().Station == station, "only selected station");
            if (station == "S08")
            {
                var ops = local.Run.Steps.Where(s => s.Outputs.ContainsKey("resource"))
                    .Select(s => (s.Outputs["resource"].Text, s.Outputs["channel"].Text)).Distinct().ToArray();
                Check(ops.Contains(("Supply-B","CH4")) && ops.Contains(("Load","CH8")) &&
                    ops.Contains(("Meter","CH8")), "target wiring " + string.Join(", ",ops));
            }
        }
        Console.WriteLine($"Station {station} stopped before load at 0.5 A, measured {expected:F3} V, single verified LiveDebug result");
        return last;
    }

    internal static async Task DebugRemote(string root)
    {
        string storage = Path.Combine(root, "live");
        var exe = Environment.GetEnvironmentVariable("ATE_RUNNER_EXE") ?? Binary("Ate.Runner.Headless");
        string file = RunPackage.Publish(root,VisualExamples.LoadSweep());
        var bytes = File.ReadAllBytes(file);
        int port = OpenPort();
        using var local = new RunnerClient(storage, exe);
        local.Request("status");
        string Admin(params string[] cmd) => Manage(exe, storage, cmd);
        Admin("enable", "127.0.0.1", port.ToString());
        Task<RemoteClient> Connect() => RemoteClient.Connect("127.0.0.1", port);
        using var client = await Connect();
        var package = await client.Upload(bytes, RunPackage.Open(file).FormatName);
        var done = await VerifyStop(client, package, "D", 4.92, storage);
        await ReadWaves(root, client, port, Admin);
        await RemoteFlowSteps(root,client,port);
        await RemoteFixedSettings(root,client);
        local.Request("configure", Path.GetFullPath("examples/stations/load-sweep-8.atestations"));
        await VerifyStop(client, package, "S08", 4.995, storage);
        local.Request("configure", Path.GetFullPath("examples/stations/load-sweep-2.atestations"));
        await VerifyStop(client, package, "L", 4.995, storage);
        var current = await Snapshot(client);
        Check(current.CanAcquire && current.Plan == "unbound" && !local.Request("status").Loaded, "candidate did not activate");
        var lease = await Take(client, current);
        var plan = new DebugPlan(lease.LeaseEpoch,lease.Revision,current.StationProfileHash,
            package.PackageId,"L",[],[],true);
        await Error("UnknownStation", () => client.Call<DebugState>("StartDebug",plan with { StationId = "D" }));
        await Error("DebugPlanInvalid", () => client.Call<DebugState>("StartDebug",
            plan with { Breakpoints = [new("unknown",0,1)] }));
        var request = Guid.NewGuid();
        var session = await client.Call<DebugState>("StartDebug",plan,requestId:request);
        var pause = await WaitDebug(client,session.DebugId,d => d.Pause != null);
        using var observer = await Connect();
        var observed = await Snapshot(observer);
        Check(observed.Debug is { Phase:"paused", Pause:null } && !observed.CanAcquire, "private controller pause");
        await Error("RunnerBusy", () => Take(observer,observed));
        await Error("HistoryDenied", () => observer.Call<RunDetail>("Result",new RunQuery(done.BatchId,done.StationRunId!.Value)));
        local.Request("defaults",expected:false);
        client.Dispose();
        await WaitDebug(observer,session.DebugId,d => d.Lost);
        var claim = new Reattach(request, pause.DebugId, lease.RecoveryId);
        await Error("QueryRequired", () => observer.Call<Lease>("Reattach",claim));
        var status = await observer.Call<Operation>("OperationStatus",new StatusQuery(request,lease.RecoveryId));
        Check(status.DebugId == pause.DebugId && status.BatchId == pause.BatchId, "lost start response");
        var reattachId = Guid.NewGuid();
        var nextLease = await observer.Call<Lease>("Reattach",claim,requestId:reattachId);
        Check(nextLease.LeaseEpoch > lease.LeaseEpoch && nextLease == await observer.Call<Lease>(
            "Reattach",claim,requestId:reattachId), "repeat attachment");
        await Error("RenewRequired",() => Signal(observer,nextLease,pause,"Continue"));
        await observer.Call<Empty>("Renew",new Control(nextLease.LeaseEpoch));
        Check((await Snapshot(observer)).Debug?.Pause?.PauseId == pause.Pause!.PauseId, "no automatic continue");
        await Error("LeaseLost", () => Signal(observer,lease,pause,"Step"));
        await Signal(observer,nextLease,pause,"Step");
        await WaitDebug(observer,pause.DebugId,d => d.Pause?.Node == "amps");
        Admin("stop-debug",pause.DebugId.ToString());
        var stopped = await WaitDebug(observer,pause.DebugId,d => d.Phase is "cancelled" or "interrupted");
        Check(stopped.Phase == "cancelled" && observer.Connected, "local stop keeps connection " + stopped.Phase);
        current = await Snapshot(observer);
        var lastLease = await Take(observer,current);
        var final = await observer.Call<DebugState>("StartDebug",plan with
            { LeaseEpoch = lastLease.LeaseEpoch, ExpectedRevision = lastLease.Revision });
        await WaitDebug(observer,final.DebugId,d => d.Pause != null);
        Admin("disable");
        Check(SpinWait.SpinUntil(() => !observer.Connected, 3000),"disable closes control");
        Check(SpinWait.SpinUntil(() => JsonSerializer.Deserialize<JsonElement>(Admin("status"))
            .GetProperty("LocalAllowed").GetBoolean(),5000), "release bench after debug cleanup");
        var archived = await new RunArchive(storage).SearchAsync(final.BatchId.ToString("N"));
        Check(archived.Rows.Single().State == TestRunState.Cancelled, "local disable cancels only debug");
        Console.WriteLine("Private pause, control generations, disconnect, explicit reattach, local stop and disable passed");
        await Clocks(root, bytes, package.Format);
        await DebugRecovery(root,exe,file);
    }

    private static async Task ReadWaves(string root, RemoteClient client, int port, Func<string[],string> admin)
    {
        var program = Project();
        var file = RunPackage.Publish(root, program);
        var image = await client.Upload(File.ReadAllBytes(file), RunPackage.Open(file).FormatName);
        var state = await Snapshot(client);
        var lease = await Take(client,state);
        var plan = new DebugPlan(lease.LeaseEpoch, lease.Revision, state.StationProfileHash,image.PackageId,"A",[],[]);
        await Error("DebugPlanInvalid", () => client.Call<DebugState>("StartDebug",
            plan with { Breakpoints = [new("wave",1,0)] }));
        await Error("DebugPlanInvalid", () => client.Call<DebugState>("StartDebug",
            plan with { Watches = ["wave"] }));
        var running = await client.Call<DebugState>("StartDebug",plan);
        var finished = await WaitDebug(client,running.DebugId,d => d.Phase == "completed");
        var query = new RunQuery(finished.BatchId,finished.StationRunId!.Value);
        var detail = await client.Call<RunDetail>("Result",query);
        var wave = detail.Waves.Single();
        var artifact = new ArtifactQuery(query.BatchId,query.StationRunId,wave.Id);
        var payload = await client.Download(artifact);
        Check(payload.Length == wave.Samples * sizeof(double), "verified waveform bytes");
        using var watcher = await RemoteClient.Connect("127.0.0.1",port);
        await Error("HistoryDenied",() => watcher.Call<History>("History",new Page()));
        admin(["permissions","false","true"]);
        var history = await watcher.Call<History>("History",new Page());
        Check(history.Items.Length == 2 && !Protocol.Json(history).ToString().Contains("DEBUG-"), "safe archive index");
        var downloaded = await watcher.Download(artifact);
        Check(payload.SequenceEqual(downloaded), "authorized waveform read");
        admin(["permissions","false","false"]);
        await Error("HistoryDenied",() => watcher.Download(artifact));
        Console.WriteLine("Read-only result, wave transfer, explicit history permission and revocation passed");
    }

    private sealed class ManualTime : TimeProvider
    {
        private long _now;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Interlocked.Read(ref _now);
        public void Advance(int seconds) => Interlocked.Add(ref _now, seconds * 1000L);
    }

    private static async Task Clocks(string root, byte[] bytes, string format)
    {
        var scheduler = new ConcurrentExclusiveSchedulerPair();
        void Dispatch(Action a) => Task.Factory.StartNew(a, default, TaskCreationOptions.None, scheduler.ExclusiveScheduler);
        var time = new ManualTime();
        using var instance = new RunnerInstance(Path.Combine(root,"clock"));
        using var host = new RunnerHost(instance, Dispatch, null,"desktop",clock:time);
        int port = OpenPort();
        host.Access.Enable("127.0.0.1",port);
        using var client = await RemoteClient.Connect("127.0.0.1",port);
        var package = await client.Upload(bytes, format);
        async Task<(Lease Lease, DebugState Session, Guid Request)> Launch()
        {
            var lease = await Take(client, await Snapshot(client));
            var request = Guid.NewGuid();
            var session = await client.Call<DebugState>("StartDebug",new DebugPlan(lease.LeaseEpoch,lease.Revision,
                null,package.PackageId,"D",[],[],true),requestId:request);
            return (lease,await WaitDebug(client,session.DebugId,d => d.Pause != null),request);
        }

        var first = await Launch();
        time.Advance(15);
        await WaitDebug(client,first.Session.DebugId,d => d.Lost);
        time.Advance(15);
        await WaitDebug(client,first.Session.DebugId,d => d.Phase == "cancelled");
        var second = await Launch();
        for (int i = 0; i < 11; i++)
        {
            time.Advance(10);
            await client.Call<Empty>("Renew",new Control(second.Lease.LeaseEpoch));
        }
        Check((await Snapshot(client)).Debug?.Phase == "paused", "still paused after 110s");
        time.Advance(10);
        await WaitDebug(client,second.Session.DebugId,d => d.Phase == "cancelled");
        var lookup = new StatusQuery(second.Request, second.Lease.RecoveryId);
        time.Advance(86399);
        Check((await client.Call<Operation>("OperationStatus",lookup)).State == "cancelled", "terminal status retained");
        time.Advance(1);
        Check((await client.Call<Operation>("OperationStatus",lookup)).State == "unknown", "terminal status expired");
        await Error("HistoryDenied", () => client.Call<RunDetail>("Result",
            new RunQuery(second.Session.BatchId,second.Session.StationRunId!.Value)));
        Console.WriteLine("Monotonic lease expiry at 15/30 s and independent 120 s pause deadline passed using injected time");
    }
}
