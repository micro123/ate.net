using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ate.Runner;

// Local UTF-8 lines. Input and waits never run on the command dispatcher.
internal sealed class OperatorSession(RunnerHost host)
{
    private readonly RunnerBench bench = host.Bench;
    private sealed record Request(string Action, string? Path = null, string[]? Serials = null, string? Station = null);
    private static readonly JsonSerializerOptions Options = new()
    {
        RespectRequiredConstructorParameters = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false, MaxDepth = 4
    };
    private string? _selected;
    private RunnerJob? Selected => _selected == null ? null : bench[_selected].Job;

    private bool Handle(Request request)
    {
        var action = request.Action;
        bool global = action is "load" or "configure" or "defaults" or "restore" or "promote" or "exit";
        if (request.Station != null)
        {
            if (!bench.Independent || global || !bench.Ids.Contains(request.Station))
                throw new InvalidDataException("操作不支持单独指定工位，或工位不存在。");
            _selected = request.Station;
        }
        else if (bench.Independent && !global && action != "status")
            throw new InvalidDataException("独立模式须指定 Station。");
        if (!bench.LocalAllowed && action is not ("status" or "wait" or "cancel" or "exit"))
            throw new InvalidOperationException("当前禁止现场操作。");
        var job = Selected;
        if (action == "scan" && job?.CanEdit == true)
        {
            // A rejected rescan cannot leave the old serials armed.
            job.SerialChanged();
            foreach (var station in job.Stations) station.Serial = "";
        }
        if ((action is "load" or "configure") != (request.Path != null) || (action == "scan") != (request.Serials != null))
            throw new InvalidDataException("参数与操作不匹配。");
        switch (action)
        {
            case "status": return true;
            case "configure" when bench.CanChange:
                bench.Configure(StationProfile.Read(request.Path!));
                return true;
            case "restore" when bench.CanChange:
                host.Library.Restore(bench, confirm:true);
                return bench.BlockReason == null;
            case "promote" when bench.CanChange && !bench.Occupied && bench.Package != null:
                host.Promote();
                return true;
            case "defaults" when bench.CanChange:
                bench.Configure(null);
                return true;
            case "load" when bench.CanChange:
                bench.Load(request.Path!);
                return bench.Package != null;
            case "scan" when job?.CanEdit == true && request.Serials is { } ids &&
                    ids.Length == job.Stations.Length && ids.All(id => id != null):
                bench.ValidateInputs(job.Stations.Select((s,i) => new StationInput(s.Id, ids[i])).ToArray());
                for (int i = 0; i < ids.Length; i++) job.Stations[i].Serial = ids[i];
                return true;
            case "discard" when job is { CanEdit: true, Preparing: true }:
                job.Discard();
                return true;
            case "confirm" when job is { CanEdit: true, NeedsCheck: true }:
                int before = job.Confirmed;
                job.ConfirmStep();
                bench.Notify(job);
                return job.Confirmed == before + 1;
            case "start" when job?.CanEdit == true:
                bench.Start(job);
                return job.Running;
            case "cancel" when job?.Running == true:
                job.Stop();
                return true;
            case "wait" when job != null: return true;
            case "review" when job is { Running: false, ReceiptPending: true }:
                job.AcceptResults();
                bench.Notify(job);
                return !job.ReceiptPending;
            case "next" when job is { Finished: true, Running: false, ReceiptPending: false }:
                bench.Next(job);
                return true;
            case "exit":
                bench.StopAll();
                return true;
            default: throw new InvalidOperationException("无效操作或操作台状态不允许。");
        }
    }

    private string Snapshot(bool ok, string? error)
    {
        var job = Selected;
        var package = bench.Package;
        return JsonSerializer.Serialize(new
        {
            Ok = ok, Error = error, bench.Recovering, Holds = bench.Ledger?.Holds, Loaded = package != null, Running = job?.Running == true, Finished = job?.Finished == true,
            ReceiptPending = job?.ReceiptPending == true, NeedsCheck = job?.NeedsCheck == true, Prompt = job?.Prompt ?? "",
            Title = package == null ? "尚未装载运行包" : $"{package.Name}    /    v{package.Version}",
            Status = job?.Status ?? bench.Status, LastDirectory = job?.LastDirectory,
            Order = bench.Profile == null ? bench.Operation.Order : null, bench.Operation.Layout, bench.Operation.Prefix, bench.Operation.Unique,
            Digest = package?.Digest, PackageId = package?.PackageId, StationProfileHash = bench.ProfileHash,
            Mode = bench.Independent ? "Independent" : "Batch",
            Resources = package?.Resources,
            StationIds = bench.Ids, bench.ScanOrder, Station = bench.Independent ? _selected : null,
            MaxParallel = package?.Stations.MaxParallel, bench.AnyRunning, bench.AnyReceipt,
            Serials = bench.Ids.Select(id => bench[id].Serial),
            States = bench.Ids.Select(id => bench[id].State),
            Stations = bench.Ids.Select(id =>
            {
                var s = bench[id];
                return new { s.Id, s.Serial, s.State, s.Job.Running, s.Job.Finished, s.Job.ReceiptPending,
                    s.Job.NeedsCheck, s.Job.Confirmed, s.Job.LastDirectory, s.Job.Preparing, s.Job.Phase, s.Job.JobId, s.Job.BatchId };
            })
        });
    }

    internal async Task Run(Task shutdown)
    {
        await bench.Invoke(() =>
        {
            void Reset() => _selected = bench.ScanOrder.FirstOrDefault();
            bench.Changed += Reset;
            Reset();
            return true;
        });
        using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true));
        using var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        while (!shutdown.IsCompleted)
        {
            var read = Task.Run(reader.ReadLine);
            if (await Task.WhenAny(read, shutdown) == shutdown || await read is not { } text) return;
            bool exit = false;
            string response;
            try
            {
                if (text.Length > 131072) throw new InvalidDataException("输入过长。");
                var request = JsonSerializer.Deserialize<Request>(text, Options) ?? throw new InvalidDataException("请求为空。");
                var result = await bench.Invoke(() =>
                {
                    bool ok = Handle(request);
                    return (Ok: ok, Job: Selected, Pending: request.Action == "exit" ? bench.Pending : Selected?.Pending);
                });
                exit = request.Action == "exit";
                if ((exit || request.Action == "wait") && result.Pending != null) await result.Pending;
                response = await bench.Invoke(() => Snapshot(result.Ok &&
                    (request.Action != "wait" || result.Job?.Finished == true), null));
            }
            catch (Exception e) { response = await bench.Invoke(() => Snapshot(false, e.Message)); }
            await writer.WriteLineAsync(response);
            if (exit) return;
        }
    }
}
