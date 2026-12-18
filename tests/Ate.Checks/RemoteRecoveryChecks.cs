using System.Diagnostics;
using System.Text.Json;
using Ate;
using Ate.Remote;
using Ate.Runner;

internal static partial class StationChecks
{
    private static async Task DebugRecovery(string root,string exe,string path)
    {
        string data = Path.Combine(root,"debug-recovery");
        Guid requested = Guid.NewGuid();
        DebugTicket accepted;
        using (var instance = new RunnerInstance(data))
        {
            accepted = new RunnerLedger(instance).AcceptDebug(requested,RunPackage.Open(path),"D");
            Check(!Directory.Exists(data),"ticket alone must not create a batch");
        }
        // Simulate a stop between durable acceptance and creating the data folder.
        using (var instance = new RunnerInstance(data))
        using (var host = new RunnerHost(instance,action => action(),null,"desktop"))
        {
            Check(host.Ledger.Holds.ContainsKey(accepted.Identity.Batch),"unconfirmed debug accepted after crash");
            host.Ledger.MarkInterrupted(accepted.Identity.Batch,"Confirmed no run was submitted");
        }

        var port = OpenPort();
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            ArgumentList={"--remote-debug","127.0.0.1",port.ToString(),"--session",data}
        };
        using var child = Process.Start(info)!;
        Guid request = Guid.NewGuid();
        Target target;
        Lease grant;
        DebugState paused;
        string state = RunnerPaths.State(data);
        try
        {
            child.StandardInput.WriteLine("""{"Action":"status"}""");
            string? hello = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8));
            Check(hello != null && JsonSerializer.Deserialize<RunnerReply>(hello)!.Ok,"new process did not start");
            using var client = await RemoteClient.Connect("127.0.0.1",port);
            target = client.Target;
            var image = RunPackage.Open(path,out var bytes);
            var package = await client.Upload(bytes,image.FormatName);
            grant = await Take(client,await Snapshot(client));
            var session = await client.Call<DebugState>("StartDebug",new DebugPlan(grant.LeaseEpoch,grant.Revision,
                null,package.PackageId,"D",[],[],true),requestId:request);
            paused = await WaitDebug(client,session.DebugId,d => d.Pause != null);
            string file = Path.Combine(state,"debug-pending",paused.BatchId.ToString("N") + ".json");
            var persisted = Durable.Read<DebugTicket>(file);
            Check(persisted.RequestId == request && persisted.DebugId == paused.DebugId &&
                persisted.StationRunId == paused.StationRunId && persisted.StationRunId != null && persisted.Phase == "running",
                "missing association at first pause");
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree:true);
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        using (var restored = new RunnerClient(data,exe))
        {
            restored.Request("status");
            restored.Load(path,expected:false);
            var summary = JsonSerializer.Deserialize<JsonElement>(Manage(exe,data,"status"));
            Check(summary.GetProperty("Holds").EnumerateObject().Single().Name == paused.BatchId.ToString() &&
                !summary.GetProperty("Listening").GetBoolean(),"unverified run must block without opening the listener");
            Manage(exe,data,"enable","127.0.0.1",port.ToString());
            using var client = await RemoteClient.Connect("127.0.0.1",port);
            var boot = client.Welcome;
            Check(target.RunnerId == boot.Target.RunnerId && target.BootId != boot.Target.BootId &&
                boot.Snapshot is { CanAcquire:false,BlockedBy:"RecoveryRequired",Debug:null },"restart identity");
            var previous = await client.Call<Operation>("OperationStatus",new StatusQuery(request,grant.RecoveryId));
            Check(previous.State == "unknown","old recovery grant accepted after reboot");
            await Error("RecoveryRequired",() => Take(client,boot.Snapshot));
            Manage(exe,data,"interrupt",paused.BatchId.ToString(),"Process terminated at a verified test stop");
        }
        using var reopened = new RunnerClient(data,exe);
        reopened.Load(path);
        var record = Path.Combine(state,"interrupted",paused.BatchId.ToString("N"));
        var original = Durable.Read<DebugTicket>(Path.Combine(record,"original.json"));
        Check(original.RequestId == request && original.DebugId == paused.DebugId &&
            original.StationRunId == paused.StationRunId && File.Exists(Path.Combine(record,"resolution.json")) &&
            !File.Exists(Path.Combine(data,paused.BatchId.ToString("N"),"review.json")),"interrupted evidence lost");
        Console.WriteLine("Durable pre-submission hold, process exit at first stop, reboot isolation and local resolution passed");
    }
}
