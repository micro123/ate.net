using Ate;
using Ate.Remote;
using Ate.Runner;

internal static partial class StationChecks
{
    // Stop a real engine worker just after its first reading. This gives the
    // client enough time to subscribe without depending on a fixed step delay.
    private static async Task MidRunObservation(string root,string mode)
    {
        var scheduler = new ConcurrentExclusiveSchedulerPair();
        void Dispatch(Action action) => Task.Factory.StartNew(action,default,TaskCreationOptions.None,scheduler.ExclusiveScheduler);
        using var instance = new RunnerInstance(Path.Combine(root,"observe-" + mode));
        var profile = Profile() with { Mode = StationMode.Independent };
        var path = RunPackage.Publish(root,Project());
        using var host = new RunnerHost(instance,Dispatch,profile,mode,path);
        var bench = host.Bench;
        int port = OpenPort();
        const string ip = "127.0.0.1";
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var live = bench.LiveReading!;
        bench.LiveReading = reading =>
        {
            live(reading);
            if (reading.Station != "S01" || reading.Before || reading.Block.Id != "read") return;
            source.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("observer did not finish");
        };
        void Start(string id)
        {
            bench[id].Serial = "TEST-PRIVATE-" + id;
            bench.Start(bench[id].Job);
        }
        Task Enable() => bench.Invoke(() =>
        {
            host.Access.Enable(ip,port);
            host.Access.SetPolicy(false,true);
            return true;
        });
        Task Disable() => bench.Invoke(() => { host.Access.Disable(); return true; });
        const string station = "S01";
        try
        {
            await bench.Invoke(() => { Start(station); return true; });
            await source.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Enable();
            using var observer = await RemoteClient.Connect(ip,port);
            var initial = await observer.Call<Subscription>("Subscribe",new Subscribe(station));
            var current = initial.Recent.Single();
            Check(current is { StationId:station,Node:"read",Seq:0 } && !initial.Snapshot.CanAcquire &&
                !Protocol.Json(initial).ToString().Contains("TEST-PRIVATE-"), "mid-run recent");
            var pending = new RunQuery(current.BatchId,current.StationRunId);
            await Error("Archiving",() => observer.Call<RunDetail>("Result",pending));
            await Error("RunnerBusy",() => Take(observer,initial.Snapshot));
            var staged = await observer.Upload(File.ReadAllBytes(path),RunPackage.Open(path).FormatName);
            Check((await Describe(observer,staged)).DebugStations.Contains("S02"),"staging while occupied");
            var finishSecond = await bench.Invoke(() => { Start("S02"); return bench["S02"].Job.Pending; });
            await finishSecond.WaitAsync(TimeSpan.FromSeconds(12));
            var ready = await Snapshot(observer);
            var second = ready.Stations.Single(row => row.StationId == "S02");
            Check(second.Phase == "next" && !ready.CanAcquire && ready.Stations.Single(row =>
                row.StationId == station).BatchId == pending.BatchId,"independent handoff while first running");
            var query = new RunQuery(second.BatchId!.Value,second.StationRunId!.Value);
            var result = await observer.Call<RunDetail>("Result",query);
            Check(result.Summary is { StationId:"S02",Integrity:true,Report:true } &&
                !Protocol.Json(result).ToString().Contains("TEST-PRIVATE-"),"verified second run");
            var other = await observer.Call<Subscription>("Subscribe",new Subscribe("S02"));
            Check(other.Recent.Length > 0 && other.Recent.All(s => s.BatchId == query.BatchId),"specific station filter");
            await bench.Invoke(() => { bench.Next(bench["S02"].Job); return true; });
            var fresh = await observer.Call<Subscription>("Subscribe",new Subscribe("S02"));
            Check(fresh.SubscriptionId != other.SubscriptionId && fresh.Recent.Length == 0 &&
                fresh.Snapshot.Stations.Single(s => s.StationId == "S02").BatchId == null, "old readings not visible");
            string wiring = Path.Combine(instance.Storage,query.BatchId.ToString("N"),"stations.json");
            var bytes = File.ReadAllBytes(wiring);
            File.WriteAllBytes(wiring,[..bytes,32]);
            await Error("EvidenceInvalid",() => observer.Call<RunDetail>("Result",query));
            File.WriteAllBytes(wiring,bytes);
            await Disable();
            await Enable();
            using var after = await RemoteClient.Connect(ip,port);
            await Error("ScopeChanged",() => after.Call<Subscription>("Subscribe",
                new Subscribe(station,initial.Snapshot.ThroughSeq,initial.Snapshot.Policy)));
            var changed = new TaskCompletionSource<Feed>(TaskCreationOptions.RunContinuationsAsynchronously);
            after.Updated += update =>
            {
                if (update.Events.Any(s => s.Node == "voltage")) changed.TrySetResult(update);
            };
            var subscription = await after.Call<Subscription>("Subscribe",new Subscribe(station));
            Check(after.Target.ListenerId != observer.Target.ListenerId &&
                subscription.Recent.Single().InvocationId == current.InvocationId,"re-open listener on same run");
            release.Set();
            var feed = await changed.Task.WaitAsync(TimeSpan.FromSeconds(8));
            Check(!feed.Gap && feed.SubscriptionId == subscription.SubscriptionId && feed.Events.All(e =>
                e.StationId == station && e.BatchId == current.BatchId && e.StationRunId == current.StationRunId &&
                e.InvocationId != current.InvocationId),"new station events only");
            await bench.Pending.WaitAsync(TimeSpan.FromSeconds(10));
            var complete = await after.Call<RunDetail>("Result",pending);
            Check(complete.Summary is { Report:true,Integrity:true,State:"Completed" },"first run unaffected");
            Console.WriteLine($"{mode}: mid-run enable/reopen, parallel handoff, per-run archive and wiring check passed");
        }
        finally
        {
            release.Set();
            await Disable();
            await bench.Pending.WaitAsync(TimeSpan.FromSeconds(15));
        }
    }
}
