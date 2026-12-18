using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ate.Runner;

// Local UTF-8 JSON lines over redirected standard streams. One request, one state snapshot.
// The same model and transition checks drive the touch console. No automatic loading or starting.
internal static class OperatorSession
{
    private sealed record Request(string Action, string? Path = null, string[]? Serials = null, string? Station = null);
    private static readonly JsonSerializerOptions Options = new()
    {
        RespectRequiredConstructorParameters = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false, MaxDepth = 4
    };

    internal static int Run(string storage, StationProfile? profile = null)
    {
        var dispatch = new ConcurrentQueue<Action>();
        var model = new RunnerModel(dispatch.Enqueue, storage);
        if (profile != null) model.Configure(profile);
        using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true));
        using var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        void Pump() { while (dispatch.TryDequeue(out var action)) action(); }
        void StopAll()
        {
            model.StopAll();
            model.Pending.GetAwaiter().GetResult();
            Pump();
        }
        bool exit = false;
        bool Handle(Request request)
        {
            bool global = request.Action is "load" or "configure" or "defaults" or "exit";
            if (request.Station != null)
            {
                if (!model.Independent || global || !model.Select(request.Station))
                    throw new InvalidDataException("操作不支持单独指定工位，或工位不存在。");
            }
            else if (model.Independent && !global && request.Action != "status")
                throw new InvalidDataException("独立模式须指定 Station。");
            var stations = model.Active?.Stations ?? [];
            bool idle = model.Loaded && !model.Running && !model.Finished;
            if (request.Action == "scan" && idle)
            {
                // An invalid rescan must never leave the previous identifiers armed.
                foreach (var station in stations) station.Serial = "";
            }
            if ((request.Action is "load" or "configure") != (request.Path != null) || (request.Action == "scan") != (request.Serials != null))
                throw new InvalidDataException("参数与操作不匹配。");
            switch (request.Action)
            {
                case "status": return true;
                case "configure" when model.CanChange:
                    model.Configure(StationProfile.Read(request.Path!));
                    return true;
                case "defaults" when model.CanChange:
                    model.Configure(null);
                    return true;
                case "load" when model.CanChange:
                    model.Load(request.Path!);
                    return model.Loaded;
                case "scan" when idle && request.Serials is { } ids && ids.Length == stations.Length && ids.All(id => id != null):
                    model.ValidateInputs(stations.Select((s,i) => new StationInput(s.Id, ids[i])).ToArray());
                    for (int i = 0; i < ids.Length; i++) stations[i].Serial = ids[i];
                    return true;
                case "confirm" when idle && model.NeedsCheck:
                    int before = model.Confirmed;
                    model.ConfirmStep();
                    return model.Confirmed == before + 1;
                case "start" when idle:
                    model.Start();
                    return model.Running;
                case "cancel" when model.Running:
                    model.Stop();
                    return true;
                case "wait" when model.Active is { } job:
                    job.Pending.GetAwaiter().GetResult();
                    Pump();
                    return model.Finished;
                case "review" when !model.Running && model.ReceiptPending:
                    model.AcceptResults();
                    return !model.ReceiptPending;
                case "next" when model.Finished && !model.Running && !model.ReceiptPending:
                    model.NextBatch();
                    return true;
                case "exit":
                    StopAll();
                    exit = true;
                    return true;
                default: throw new InvalidOperationException("无效操作或操作台状态不允许。");
            }
        }

        try
        {
            while (!exit && reader.ReadLine() is { } text)
            {
                Pump();
                bool ok = false;
                string? error = null;
                try
                {
                    if (text.Length > 131072) throw new InvalidDataException("输入过长。");
                    var request = JsonSerializer.Deserialize<Request>(text, Options) ?? throw new InvalidDataException("请求为空。");
                    ok = Handle(request);
                }
                catch (Exception e) { error = e.Message; }
                writer.WriteLine(JsonSerializer.Serialize(new
                {
                    Ok = ok, Error = error, model.Loaded, model.Running, model.Finished, model.ReceiptPending,
                    model.NeedsCheck, model.Prompt, model.Title, model.Status, model.LastDirectory,
                    Order = model.Profile == null ? model.Operation.Order : null, model.Operation.Layout, model.Operation.Prefix, model.Operation.Unique,
                    Digest = model.Package?.Digest, StationProfileHash = model.Package?.Stations.Digest,
                    Mode = model.Independent ? "Independent" : "Batch",
                    StationIds = model.Ids, model.ScanOrder, Station = model.Independent ? model.Selected : null,
                    MaxParallel = model.Package?.Stations.MaxParallel, model.AnyRunning, model.AnyReceipt,
                    Serials = model.Ids.Select(id => model[id].Serial),
                    States = model.Ids.Select(id => model[id].State),
                    Stations = model.Ids.Select(id =>
                    {
                        var s = model[id];
                        return new { s.Id, s.Serial, s.State, s.Job.Running, s.Job.Finished, s.Job.ReceiptPending,
                            s.Job.NeedsCheck, s.Job.Confirmed, s.Job.LastDirectory };
                    })
                }));
            }
            return 0;
        }
        finally { StopAll(); }
    }
}
