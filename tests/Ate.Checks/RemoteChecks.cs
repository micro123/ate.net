using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Ate;
using Ate.Remote;
using Ate.Runner;
using Ate.Visual;

internal static partial class StationChecks
{
    private static int OpenPort()
    {
        using var candidate = new TcpListener(IPAddress.Loopback, 0);
        candidate.Start();
        return ((IPEndPoint)candidate.LocalEndpoint).Port;
    }

    private static async Task Error(string code, Func<Task> action)
    {
        try { await action(); }
        catch (RemoteError e) when (e.Code == code) { return; }
        throw new InvalidOperationException("Expected remote rejection " + code);
    }

    private static Task<Ate.Remote.Snapshot> Snapshot(RemoteClient client) =>
        client.Call<Ate.Remote.Snapshot>("Snapshot", new Empty());
    private static Task<Library> Packages(RemoteClient client) => client.Call<Library>("Packages", new Page());
    private static Task<Lease> Take(RemoteClient client, Snapshot state) =>
        client.Call<Lease>("Acquire", new Acquire(state.Revision, state.StationProfileHash));
    private static Task<StationPlanInfo> Describe(RemoteClient client, ReleaseInfo candidate) =>
        client.Call<StationPlanInfo>("DescribeStations", new PackageQuery(candidate.PackageId));

    internal static async Task Remote(string root)
    {
        DiscoveryRecords();
        string storage = Path.Combine(root, "remote");
        var exe = Environment.GetEnvironmentVariable("ATE_RUNNER_EXE") ?? Binary("Ate.Runner.Headless");
        await RemoteBoundaries(root,exe);
        await MidRunObservation(root,"desktop");
        await MidRunObservation(root,"headless");
        var source = VisualExamples.LoadSweep();
        var first = RunPackage.Publish(root, source);
        var second = RunPackage.Publish(root, source with { Operator = source.Operator with { Order = "DBCA" } });
        var bytes = File.ReadAllBytes(first);
        var format = RunPackage.Open(first).FormatName;
        int port = OpenPort();
        string address = "127.0.0.1";
        JsonElement Admin(params string[] commands) =>
            JsonSerializer.Deserialize<JsonElement>(Manage(exe, storage, commands));
        RemoteClient Connect() => RemoteClient.Connect(address, port).GetAwaiter().GetResult();
        Guid runner;
        using (var local = new RunnerClient(storage, exe))
        {
            local.Request("status");
            Check(!Admin("status").GetProperty("Listening").GetBoolean(), "default closed");
            Check(Admin("enable", address, port.ToString()).GetProperty("Listening").GetBoolean(), "listen");
            await Error("VersionMismatch", () => RemoteClient.Connect(address, port, hello:new Hello(2)));
            using var studio = Connect();
            using var observer = Connect();
            runner = studio.Target.RunnerId;
            var empty = studio.Welcome.Snapshot;
            Check(empty.Plan == "empty" && empty.StationIds.Length == 0 && empty.CanAcquire && !empty.AllowActivate,
                "empty snapshot");
            await Error("BadRequest", () => studio.Call<Lease>("Acquire", new { ExpectedRevision = empty.Revision }));
            await Error("StationProfileChanged", () => studio.Call<Lease>("Acquire", new Acquire(empty.Revision, "wrong")));
            var candidate = await studio.Upload(bytes, format);
            Check((await observer.Upload(bytes, format)) == candidate && (await Packages(studio)).Candidates.Length == 1,
                "deduplicated immutable candidate");
            var plan = await Describe(studio, candidate);
            Check(plan.StationIds.SequenceEqual(["A","B","C","D"]) && plan.DebugStations.Length == 4, "default plan");
            var latest = await studio.Upload(File.ReadAllBytes(second), format);
            var order = await Describe(observer, latest);
            Check(order.ScanOrder.SequenceEqual(["D","B","C","A"]) && order.StationIds.SequenceEqual(plan.StationIds),
                "candidate scan order");
            var lease = await Take(studio, empty);
            await Error("Controlled", () => Take(observer, empty));
            local.Load(first, expected:false);
            await Error("ActivationDenied", () => studio.Call<ActivationResult>("Activate",
                new Activation(lease.LeaseEpoch, lease.Revision, null, candidate.PackageId, null, null)));
            Admin("permissions", "true", "false");
            await Error("RevisionChanged", () => studio.Call<ActivationResult>("Activate",
                new Activation(lease.LeaseEpoch, lease.Revision, null, candidate.PackageId, null, null)));
            long revision = (await Snapshot(studio)).Revision;
            var id = Guid.NewGuid();
            var set = new Activation(lease.LeaseEpoch, revision, null, candidate.PackageId, null, null);
            var active = await studio.Call<ActivationResult>("Activate", set, requestId:id);
            Check(active.Current == candidate && active.Previous == null && local.Request("status").Loaded,
                "first activation explicit nulls");
            Check((await studio.Call<ActivationResult>("Activate",set,requestId:id)) == active, "idempotent");
            await Error("RequestConflict", () => studio.Call<ActivationResult>("Activate",set with
                { PackageId = latest.PackageId },requestId:id));
            var op = await observer.Call<Operation>("OperationStatus", new StatusQuery(id, lease.RecoveryId));
            Check(op.State == "completed" && op.PackageId == candidate.PackageId, "lost activation reply");
            var ready = await Snapshot(observer);
            local.Request("scan", serials:["SECRET-01","SECRET-02","SECRET-03","SECRET-04"]);
            var busy = await Snapshot(observer);
            Check(!busy.CanAcquire && busy.Stations.All(s => s.Phase == "preparing") &&
                !Protocol.Json(busy).ToString().Contains("SECRET"), "no DUT identifiers");
            await Error("RunnerBusy", () => Take(studio, ready));
            local.Request("discard");
            var profile = Path.GetFullPath("examples/stations/load-sweep-8.atestations");
            local.Request("configure", profile);
            await Error("RevisionChanged", () => Take(studio, ready));
            var wired = await Describe(studio,candidate);
            Check(wired.DebugStations.Length == 8 && wired.Mode == "Independent" && wired.StationProfileHash != null,
                "target computes wired plan");
            var locked = await Take(studio, await Snapshot(studio));
            local.Request("scan",serials:["UNIT-000"],station:"S01",expected:false);
            local.Request("defaults",expected:false);
            Check(local.Request("status").Serials.All(string.IsNullOrEmpty), "lease rejects inputs without mutation");
            await studio.Call<Empty>("Release", new Control(locked.LeaseEpoch));
            local.Request("defaults");
            lease = await Take(studio, await Snapshot(studio));
            var updated = await studio.Call<ActivationResult>("Activate", new Activation(lease.LeaseEpoch, lease.Revision,
                null, latest.PackageId, candidate.PackageId, candidate.PackageId));
            Check(updated.Previous == candidate && updated.Current == latest, "previous package");
            lease = await Take(observer, await Snapshot(observer));
            var rollback = await observer.Call<ActivationResult>("Activate", new Activation(lease.LeaseEpoch, lease.Revision,
                null, candidate.PackageId, latest.PackageId, latest.PackageId, candidate.PackageId));
            Check(rollback.Current == candidate && rollback.Previous == latest, "rollback on second client");
            Admin("disable");
            Check(SpinWait.SpinUntil(() => !studio.Connected && !observer.Connected, 3000), "connections closed");
            Admin("enable", address, port.ToString());
            using var reopened = Connect();
            Check(reopened.Target.ListenerId != studio.Target.ListenerId, "new activation");
            await Error("TargetChanged", () => reopened.Call<Snapshot>("Snapshot", new Empty(), target:studio.Target));
            Check((await Packages(reopened)).Current == candidate, "retained current");
            await ObserveNormal(root, local, reopened, format);
            var watch = Environment.GetEnvironmentVariable("ATE_MDNS_ADDRESS");
            if (watch != null)
            {
                Admin("disable");
                var link = NetworkLink.Available().Single(i => i.Address.Equals(IPAddress.Parse(watch)));
                var found = new TaskCompletionSource<DiscoveryEntry>(TaskCreationOptions.RunContinuationsAsynchronously);
                var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var browse = Discovery.Browse(link, rows =>
                {
                    if (rows.SingleOrDefault(r => r.Port == port && r.Addresses.Contains(link.Address)) is { } entry)
                        found.TrySetResult(entry);
                    else if (found.Task.IsCompleted) gone.TrySetResult();
                });
                Check(Admin("enable",watch,port.ToString()).GetProperty("Discovery").GetString() == "已发布","announce on chosen link");
                var selected = await found.Task.WaitAsync(TimeSpan.FromSeconds(7));
                var fresh = await Discovery.Resolve(link, selected, link.Address, default);
                using var discovered = await RemoteClient.Connect(watch, fresh.Port, expectedRunnerId:runner,
                    announcedListener:fresh.ListenerId);
                Check(discovered.Welcome.Mode == fresh.Mode, "mDNS to TCP");
                Admin("disable");
                await gone.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Console.WriteLine("Selected-link multicast discovery, re-resolution, handshake and goodbye passed");
            }
        }
        using (var restart = new RunnerClient(storage, exe))
        {
            Check(restart.Request("status").Loaded && !Admin("status").GetProperty("Listening").GetBoolean(),
                "restart restores current without enabling network");
            Admin("enable",address,port.ToString());
            using var studio = Connect();
            Check(studio.Target.RunnerId == runner && !studio.Welcome.Snapshot.AllowActivate, "stable instance, reset permissions");
        }
        Console.WriteLine("Remote TCP, explicit listener, upload, profiles, opt-in activation, rollback, stale requests and restart passed");
    }

    private static async Task ObserveNormal(string root, RunnerClient local, RemoteClient remote, string format)
    {
        var program = VisualExamples.LoadSweep();
        var slow = program with { Blocks = [..program.Blocks, new("delay", BlockKind.Wait, "稳定", Value:2500)] };
        string path = RunPackage.Publish(root, slow);
        local.Load(path);
        local.Scan("PRIVATE");
        local.Request("start");
        Subscription? subscription = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while (subscription == null || subscription.Recent.Length == 0)
        {
            await Task.Delay(80, timeout.Token);
            subscription = await remote.Call<Subscription>("Subscribe", new Subscribe("D"), timeout.Token);
        }
        Check(subscription.Recent.All(s => s.StationId == "D") &&
            !Protocol.Json(subscription).ToString().Contains("PRIVATE") && !subscription.Snapshot.CanAcquire &&
            subscription.Snapshot.Stations.Length == 4, "mid-batch observer privacy");
        var state = subscription.Snapshot;
        await Error("RunnerBusy", () => Take(remote, state));
        var staged = await remote.Upload(File.ReadAllBytes(path), format);
        Check(staged.PackageId == RunPackage.Open(path).PackageId && local.Request("status").Running, "stage while busy");
        local.Request("cancel");
        var done = local.Request("wait");
        Check(done.Finished && local.Request("status").States.All(s => s.Contains("已取消")), "observer cannot interrupt");
        var awaitingNext = await Snapshot(remote);
        await Error("RunnerBusy", () => Take(remote, awaitingNext));
        local.Request("next");
        var cleared = await remote.Call<Subscription>("Subscribe", new Subscribe("D"));
        Check(cleared.Recent.Length == 0 && cleared.Snapshot.CanAcquire, "clear only on replacement");
        Console.WriteLine("Mid-run observer, station filtering, privacy, staging without interrupt and handoff passed");
    }

    private static void DiscoveryRecords()
    {
        Guid listener = Guid.NewGuid();
        var ep = new IPEndPoint(IPAddress.Parse("192.0.2.48"), 48020);
        var message = ServiceRecords.Announcement(ep, listener, "desktop");
        var packet = ServiceRecords.Parse(message, 12);
        var cache = new ServiceCache(12, TimeProvider.System);
        cache.Add(packet);
        var selected = cache.List().Single();
        Check(selected.Complete && selected.Port == 48020 && selected.ListenerId == listener &&
            selected.Addresses.Single().Equals(ep.Address) && selected.Mode == "desktop" &&
            packet.Records.Single(r => r.Type == 16).Text?.Length == 4, "DNS-SD linkage");
        Check(!selected.StillMatches(selected with { Port = 48021 }, ep.Address), "port changed");
        var txt = packet.Records.Single(r => r.Type == 16);
        cache.Add(packet with { Records = [txt with { Text = ["txtvers=2","proto=1","mode=desktop","listen=" + listener] }] });
        Check(cache.List().Single() is { Complete:false, ListenerId:null, Mode:null }, "unknown TXT version ignored");
        cache.Add(ServiceRecords.Parse(ServiceRecords.Announcement(ep, listener, "desktop", true),12));
        Check(cache.List().Length == 0, "goodbye");
        var ipv6 = new IPEndPoint(IPAddress.Parse("fe80::2"), 48020);
        cache.Add(ServiceRecords.Parse(ServiceRecords.Announcement(ipv6, listener, "headless"),12));
        Check(cache.List().Single().Addresses.Single().ScopeId == 12, "preserve IPv6 interface");
        var cursor = new LiveFeed();
        var batch = Guid.NewGuid();
        var run = Guid.NewGuid();
        cursor.Reset(true);
        var block = VisualExamples.LoadSweep().Blocks[0];
        void Read(string station) => cursor.Record(new(station,block,false,1,SimpleSharp.TestEngine.TestVerdict.Pass)
            { Invocation = Guid.NewGuid(), Batch = batch, Run = run });
        Read("S01"); Read("S02"); Read("S01");
        var filtered = cursor.Read("S01",0,new HashSet<Guid> { batch });
        Check(!filtered.Gap && filtered.Through == 3 && filtered.Values.Select(v => v.Seq).SequenceEqual([1L,3L]),
            "filtered sequence is not loss");
        for (int i = 0; i < LiveFeed.Capacity; i++) Read("S02");
        Check(cursor.Read("S01",0,new HashSet<Guid> { batch }).Gap, "true cache eviction");
        Console.WriteLine("Discovery records, unknown version, IPv6 scope, filtered cursor and gap passed");
    }
}
