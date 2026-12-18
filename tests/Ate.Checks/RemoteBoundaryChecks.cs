using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Ate;
using Ate.Remote;
using Ate.Runner;
using Ate.Visual;

internal static partial class StationChecks
{
    private static async Task RemoteBoundaries(string root, string exe)
    {
        string storage = Path.Combine(root,"boundary");
        var port = OpenPort();
        const string address = "127.0.0.1";
        using var local = new RunnerClient(storage,exe);
        local.Request("status");
        void Enable() => Manage(exe,storage,"enable",address,port.ToString());
        Task<RemoteClient> Connect() => RemoteClient.Connect(address,port);
        Enable();
        var path = RunPackage.Publish(root,VisualExamples.LoadSweep());
        byte[] bytes = File.ReadAllBytes(path);
        var package = RunPackage.Open(path);
        await Error("DifferentRunner",() => RemoteClient.Connect(address,port,expectedRunnerId:Guid.NewGuid()));
        await Error("StaleDiscovery",() => RemoteClient.Connect(address,port,announcedListener:Guid.NewGuid()));
        using (var legacy = await RemoteClient.Connect(address,port,hello:new Hello(DynamicStations:false)))
        {
            Check(!legacy.Welcome.Snapshot.CanAcquire && legacy.Welcome.Controls.Length == 0,"dynamic stations required");
            await Error("CapabilityMissing",() => Take(legacy,legacy.Welcome.Snapshot));
            await Error("CapabilityMissing",() => legacy.Upload(bytes,package.FormatName));
        }
        using (var client = await Connect())
        {
            string staging = Path.Combine(RunnerPaths.State(storage),"incoming");
            var upload = new Upload(package.PackageId,bytes.Length,package.FormatName);
            Task<UploadReady> Begin() => client.Call<UploadReady>("BeginUpload",upload);
            await Error("PackageTooLarge", () => client.Call<UploadReady>("BeginUpload",
                upload with { Format=RunPackage.Format,Length=5_000_001 }));
            async Task<TcpClient> Open(Ticket ticket)
            {
                var socket = new TcpClient();
                await socket.ConnectAsync(address,port);
                await Protocol.Send(socket.GetStream(),new Command("Transfer",Guid.NewGuid(),client.Target,Protocol.Json(ticket)),default);
                return socket;
            }
            var changed = bytes.ToArray();
            changed[0] ^= 1;
            foreach (byte[] payload in new byte[][] { bytes[..^1], [..bytes,0], changed })
            {
                var ticket = (await Begin()).Ticket!;
                using var socket = await Open(ticket);
                var stream = socket.GetStream();
                await stream.WriteAsync(payload);
                socket.Client.Shutdown(SocketShutdown.Send);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                try { Check(await stream.ReadAsync(new byte[1],timeout.Token) == 0,"incomplete transfer acknowledged"); }
                catch (IOException) { } // Reset and EOF both terminate a rejected transfer.
                await Error("UnknownTransfer",() => client.Call<ReleaseInfo>("CommitUpload",new Commit(ticket.TransferId)));
                Check(!Directory.EnumerateFiles(staging,"*.part").Any(),"partial file retained");
            }
            var partial = (await Begin()).Ticket!;
            using var interrupted = await Open(partial);
            await interrupted.GetStream().WriteAsync(bytes.AsMemory(0,8));
            Check(SpinWait.SpinUntil(() => Directory.EnumerateFiles(staging,"*.part").Any(),3000),"no in-progress data");
            Manage(exe,storage,"disable");
            Check(SpinWait.SpinUntil(() => !client.Connected && !Directory.EnumerateFiles(staging,"*.part").Any(),3000),
                "disabled listener retained connection or file");
        }
        Enable();
        using var studio = await Connect();
        Check((await Packages(studio)).Candidates.Length == 0,"partial data became a package");
        await Error("PackageMismatch",() => studio.Upload(bytes,RunPackage.Format));
        var stored = await studio.Upload(bytes,package.FormatName);
        Check(stored.PackageId == package.PackageId,"retry complete transfer");
        Console.WriteLine("Identity pins, capabilities, interrupted transfers, wrong lengths, digest and retry passed");
        await Capacity(root,local,studio,stored);
        await RetainOriginal(root,exe,storage,local,studio,stored);
    }

    private static async Task Capacity(string root, RunnerClient local, RemoteClient studio, ReleaseInfo package)
    {
        int size = 0;
        foreach (int count in new[] {1,33,StationProfile.Maximum})
        {
            var ids = Enumerable.Range(1,count).Select(i => $"Station{i:D17}").ToArray();
            var profile = new StationProfile(ids,StationMode.Independent,Math.Min(8,count),[]);
            string path = Path.Combine(root,$"capacity-{count}.atestations");
            profile.Save(path);
            local.Request("configure",path);
            var sub = await studio.Call<Subscription>("Subscribe",new Subscribe(ids[^1]));
            var view = sub.Snapshot;
            Check(view.Plan == "unbound" && view.StationIds.SequenceEqual(ids) &&
                view.Stations.All(s => s.Phase == "unbound") && view.ScanOrder.SequenceEqual(ids),"complete station table");
            var plan = await Describe(studio,package);
            Check(plan.DebugStations.SequenceEqual(ids) && plan.Mode == "Independent",
                "fully virtual candidate must use the target's complete plan");
            await Error("IncompleteSnapshot",() => Task.Run(() => RemoteClient.Validate(view with { Stations=view.Stations[..^1] })));
            if (count != StationProfile.Maximum) continue;
            // Exercise the largest projection including all job/run IDs and a full page of readings.
            // These are synthetic wire records, not 256 live hardware executions.
            var rows = ids.Select(id => new StationState(id,"archiving",Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),
                true,"Indeterminate")).ToArray();
            var samples = Enumerable.Range(1,96).Select(i => new Sample(i,rows[^1].BatchId!.Value,
                rows[^1].StationRunId!.Value,Guid.NewGuid(),ids[^1],new string('n',80),double.MaxValue,"kWh",
                "Indeterminate",DateTimeOffset.UtcNow,1234.5)).ToArray();
            var data = new Feed(sub.SubscriptionId,view with { Stations=rows,ThroughSeq=96 },samples,false);
            var frame = Protocol.Encode(new Reply(Guid.Empty,null,Protocol.Json(data)));
            size = frame.Length - 4;
            var decoded = (await Protocol.Receive<Reply>(new MemoryStream(frame),default)).Data.As<Feed>();
            RemoteClient.Validate(decoded.Snapshot);
            Check(decoded.Snapshot.Stations.Length == 256 && decoded.Events.Length == 96,"full frame round trip");
            await Error("FrameSize",() => Task.Run(() => Protocol.Encode(new string('x',Protocol.FrameLimit))));
        }
        string mismatched = Path.Combine(root,"removed-role.atestations");
        Profile().Save(mismatched);
        local.Request("configure",mismatched);
        var incompatible = await Describe(studio,package);
        Check(incompatible.RunRestriction == "StationPlanIncompatible" && incompatible.DebugStations.Length == 0,
            "unavailable instrument role must not run");
        local.Request("defaults");
        Console.WriteLine($"Complete 1/33/256 station snapshots, 256-row and 96-sample frame {size}/{Protocol.FrameLimit} bytes passed");
    }

    private static async Task RetainOriginal(string root, string exe, string storage, RunnerClient local,
        RemoteClient studio, ReleaseInfo next)
    {
        var source = VisualExamples.LoadSweep() with { Name="Original" };
        var path = RunPackage.Publish(root,source);
        var original = RunPackage.Open(path,out var bytes);
        local.Load(path);
        Manage(exe,storage,"permissions","true","false");
        var lease = await Take(studio,await Snapshot(studio));
        var change = new Activation(lease.LeaseEpoch,lease.Revision,null,next.PackageId,original.PackageId,null);
        Task<ActivationResult> Switch() => studio.Call<ActivationResult>("Activate",change);
        File.Delete(path);
        await Error("PreviousMissing",Switch);
        File.WriteAllBytes(path,[..bytes,(byte)' ']);
        await Error("PackageMismatch",Switch);
        var revised = RunPackage.Publish(Path.Combine(root,"changed"),source with { Nominal=source.Nominal+0.1 });
        Check(RunPackage.Open(revised).Version == original.Version,"same version fixture");
        File.Copy(revised,path,true);
        await Error("PackageMismatch",Switch);
        Check((await Packages(studio)) is { Current:null,Previous:null } &&
            (await Snapshot(studio)).Effective?.PackageId == original.PackageId,"retained exact version after rejected change");
        await studio.Upload(bytes,original.FormatName);
        var switched = await Switch();
        var id = switched.Previous?.PackageId;
        Check(id == original.PackageId && switched.Current == next,"verified older candidate");
        string retained = Path.Combine(RunnerPaths.State(storage),"packages",id + ".atepkg");
        Check(File.ReadAllBytes(retained).SequenceEqual(bytes) &&
            Convert.ToHexString(SHA256.HashData(bytes)) == id,"retained bytes");
        Console.WriteLine("Activation preserves exact temporary package or rejects missing, whitespace and same-version replacement");
    }
}
