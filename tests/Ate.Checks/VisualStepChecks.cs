using Ate;
using Ate.Remote;
using Ate.Visual;

internal static partial class StationChecks
{
    internal static VisualProject NestedCalls() => new("NestedCalls",
    [
        new("inner", BlockKind.Group, "采集与检查"),
        new("read", BlockKind.Constant, "采样", "inner", Value: 7, Unit: "V"),
        new("check", BlockKind.Check, "判定", "inner","read", Low: 6, High: 8, Unit: "V"),
        new("outer", BlockKind.Group, "复核流程"),
        new("again", BlockKind.Call, "复核采样", "outer", "inner"),
        new("record", BlockKind.Note, "复核完成", "outer"),
        new("loop", BlockKind.Repeat, "重复复核", Value: 2),
        new("repeatCall", BlockKind.Call, "再次复核", "loop", "outer"),
        new("done", BlockKind.Note, "本轮结束", "loop"),
        new("end", BlockKind.Note, "全部完成")
    ]);

    internal static VisualProject FixedSettings() => new("FixedSettings",
    [
        new("supply", BlockKind.Supply, "电源设定", Value:5.01, Unit:"V"),
        new("delay", BlockKind.Wait, "等待", Value:20, Unit:"ms"),
        new("load", BlockKind.Load, "负载设定", Value:0.75, Unit:"A"),
        new("read", BlockKind.Read, "读取电压", Unit:"V"),
        new("report", BlockKind.Report, "记录", Input:"read", Unit:"V")
    ]);

    private static async Task RemoteFixedSettings(string root, RemoteClient client)
    {
        string file = RunPackage.Publish(root,FixedSettings());
        var package = await client.Upload(File.ReadAllBytes(file),RunPackage.Open(file).FormatName);
        var state = await Snapshot(client);
        var lease = await Take(client,state);
        var plan = new DebugPlan(lease.LeaseEpoch,lease.Revision,state.StationProfileHash,package.PackageId,
            "A",[new("supply",1,5.01)],[]);
        await Error("DebugPlanInvalid", () => client.Call<DebugState>("StartDebug",
            plan with { Breakpoints = [new("read",1,0)] }));
        var start = await client.Call<DebugState>("StartDebug",plan);
        var first = await WaitDebug(client,start.DebugId,s => s.Pause != null);
        Check(first.Pause is { Node:"supply", Input:5.01, Location.Reason:"condition" }, "remote fixed voltage");
        var settings = new DebugSettings([new("delay",2,20),new("load",3,0.75)],[]);
        await client.Call<DebugState>("Continue",
            new DebugAction(lease.LeaseEpoch,first.DebugId,first.Pause!.PauseId,settings));
        var next = await WaitDebug(client,start.DebugId,s => s.Pause != null && s.Pause.PauseId != first.Pause.PauseId);
        Check(next.Pause is { Node:"delay", Input:20, Location.Reason:"condition" }, "remote fixed delay");
        await Signal(client,lease,next,"Continue");
        var end = await WaitDebug(client,start.DebugId,s => s.Phase == "completed" ||
            s.Pause != null && s.Pause.PauseId != next.Pause!.PauseId);
        Check(end.Phase == "completed", "strict comparison skips equal fixed load");
        Console.WriteLine("Remote fixed settings: supply, live wait condition, strict load comparison and unsupported read passed");
    }

    private static async Task RemoteFlowSteps(string root, RemoteClient client, int port)
    {
        string file = RunPackage.Publish(root,NestedCalls());
        var package = await client.Upload(File.ReadAllBytes(file),RunPackage.Open(file).FormatName);
        var plan = await Describe(client,package);
        Check(plan.DebugStations.Contains("A") && client.Welcome.Controls.Contains("StepOut") &&
            client.Welcome.Controls.Contains("StepOver") && client.Welcome.Controls.Contains("DebugSettings"),
            "remote flow controls " + plan.DebugRestriction);
        var lease = await Take(client,await Snapshot(client));
        var request = new DebugPlan(lease.LeaseEpoch, lease.Revision, plan.StationProfileHash,
            package.PackageId,"A",[],[],true);
        var start = await client.Call<DebugState>("StartDebug",request);
        var paused = await WaitDebug(client,start.DebugId,s => s.Pause != null);
        Check(paused.Pause is { Node:"inner", Location.Parents.Length:0 },"start at top");
        await Error("NoCaller",() => Signal(client,lease,paused,"StepOut"));
        var first = paused;
        async Task Advance(string method, string next, DebugSettings? settings = null)
        {
            var id = paused.Pause!.PauseId;
            await client.Call<DebugState>(method,new DebugAction(lease.LeaseEpoch,paused.DebugId,id,settings));
            paused = await WaitDebug(client,start.DebugId,s => s.Pause != null && s.Pause.PauseId != id);
            Check(paused.Pause!.Node == next, $"{method}: expected {next}, received {paused.Pause.Node}");
        }
        await Advance("StepOver","outer");
        await Error("StalePause",() => Signal(client,lease,first,"StepOver"));
        await Advance("Step","again");
        await Advance("Step","read");
        Check(paused.Pause!.Location!.Parents.SequenceEqual(["outer","again"]),"dynamic call path");
        await Advance("StepOut","record");
        await Advance("StepOut","loop");
        var invalid = new DebugSettings([new("again",1,1)],[]);
        await Error("DebugPlanInvalid", () => client.Call<DebugState>("StepOver",
            new DebugAction(lease.LeaseEpoch,paused.DebugId,paused.Pause!.PauseId,invalid)));
        await Advance("StepOver","check",new([new("check",1,7)],["read"]));
        var point = paused.Pause!;
        Check(point.Location is { Reason:"condition" } &&
            point.Location.Parents.SequenceEqual(["loop","repeatCall","again"]) &&
            point.Watches["read"] == 7, "conditional hit interrupts step over, watched input");
        await Advance("StepOut","record",new([],[]));
        await Advance("StepOut","done");
        await Advance("Step","loop");
        Check(paused.Pause!.Input == 2 && paused.Pause.Watches.Count == 0,"second iteration, watches cleared");
        await Advance("StepOver","end");
        await Signal(client,lease,paused,"StepOver");
        await WaitDebug(client,start.DebugId,s => s.Phase == "completed");

        using var legacy = await RemoteClient.Connect("127.0.0.1",port,hello:new Hello(Minor:0));
        Check(!legacy.Welcome.Controls.Contains("StepOver") && legacy.Welcome.Minor == 0,"1.0 capabilities");
        var old = await Take(legacy,await Snapshot(legacy));
        var job = await legacy.Call<DebugState>("StartDebug",request with { LeaseEpoch = old.LeaseEpoch, ExpectedRevision = old.Revision });
        var stop = await WaitDebug(legacy,job.DebugId,s => s.Pause != null);
        Check(stop.Pause!.Location == null && !Protocol.Json(stop.Pause).TryGetProperty("location",out _),"1.0 pause schema");
        await Error("CapabilityMissing",() => Signal(legacy,old,stop,"StepOver"));
        await Signal(legacy,old,stop,"Step");
        stop = await WaitDebug(legacy,job.DebugId,s => s.Pause?.Node == "read");
        await Signal(legacy,old,stop,"Continue");
        await WaitDebug(legacy,job.DebugId,s => s.Phase == "completed");
        Console.WriteLine("Remote flow stepping, nested calls, live breakpoints, watches and 1.0 compatibility passed");
    }
}
