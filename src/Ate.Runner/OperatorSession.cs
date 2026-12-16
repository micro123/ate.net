using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ate.Runner;

// Local UTF-8 JSON lines over redirected standard streams. One request, one state snapshot.
// The same model and transition checks drive the touch console. No automatic loading or starting.
internal static class OperatorSession
{
    private sealed record Request(string Action, string? Path = null, string[]? Serials = null);
    private static readonly JsonSerializerOptions Options = new()
    {
        RespectRequiredConstructorParameters = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false, MaxDepth = 4
    };

    internal static int Run(string storage)
    {
        var dispatch = new ConcurrentQueue<Action>();
        var model = new RunnerModel(dispatch.Enqueue, storage);
        using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true));
        using var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        void Pump() { while (dispatch.TryDequeue(out var action)) action(); }
        void Wait() { model.Pending.GetAwaiter().GetResult(); Pump(); }
        bool exit = false;
        bool Handle(Request request)
        {
            bool idle = model.Loaded && !model.Running && !model.Finished;
            if (request.Action == "scan" && idle)
            {
                // An invalid rescan must never leave the previous identifiers armed.
                model.SerialA = model.SerialB = model.SerialC = model.SerialD = "";
            }
            if ((request.Action == "load") != (request.Path != null) || (request.Action == "scan") != (request.Serials != null))
                throw new InvalidDataException("参数与操作不匹配。");
            switch (request.Action)
            {
                case "status": return true;
                case "load" when !model.Running && !model.ReceiptPending:
                    model.Load(request.Path!);
                    return model.Loaded;
                case "scan" when idle && request.Serials is { } ids && ids.Length == model.Operation.Order.Length && ids.All(id => id != null):
                    model.Package!.ValidateInputs(ids.Select((id,i) => new StationInput("ABCD"[i].ToString(), id)).ToArray());
                    model.SerialA = ids[0];
                    if (!model.Single) (model.SerialB, model.SerialC, model.SerialD) = (ids[1], ids[2], ids[3]);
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
                case "wait":
                    Wait();
                    return model.Finished;
                case "review" when !model.Running && model.ReceiptPending:
                    model.AcceptResults();
                    return !model.ReceiptPending;
                case "next" when model.Finished && !model.Running && !model.ReceiptPending:
                    model.NextBatch();
                    return true;
                case "exit":
                    model.Stop();
                    Wait();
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
                    if (text.Length > 32768) throw new InvalidDataException("输入过长。");
                    var request = JsonSerializer.Deserialize<Request>(text, Options) ?? throw new InvalidDataException("请求为空。");
                    ok = Handle(request);
                }
                catch (Exception e) { error = e.Message; }
                writer.WriteLine(JsonSerializer.Serialize(new
                {
                    Ok = ok, Error = error, model.Loaded, model.Running, model.Finished, model.ReceiptPending,
                    model.NeedsCheck, model.Prompt, model.Title, model.Status, model.LastDirectory,
                    model.Operation.Order, model.Operation.Layout, model.Operation.Prefix, model.Operation.Unique,
                    Digest = model.Package?.Digest,
                    Serials = new[] { model.SerialA, model.SerialB, model.SerialC, model.SerialD }.Take(model.Operation.Order.Length),
                    States = new[] { model.StateA, model.StateB, model.StateC, model.StateD }.Take(model.Operation.Order.Length)
                }));
            }
            return 0;
        }
        finally { model.Stop(); Wait(); }
    }
}
