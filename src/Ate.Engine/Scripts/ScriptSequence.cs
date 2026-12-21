using System.Text.Json;
using System.Text.Json.Serialization;
using SimpleSharp.TestEngine;

namespace Ate.Scripts;

internal sealed record ScriptRequest(string Label, string Command, double Argument, string Item, string Unit, double Low, double High, int RecipeNumber = 0,
    int TimeoutMs = 5000, int DelayMs = 0);

internal sealed class ScriptSequence : IDisposable
{
    private const int StepLimit = 64;
    private static readonly JsonSerializerOptions Json = new()
    {
        RespectRequiredConstructorParameters = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 4
    };
    internal readonly ScriptWorker Worker;
    internal ScriptRequest? Next;
    private Exception? _pendingError;
    private int _count;
    internal Action<int>? StepStarted { get; init; }
    internal readonly LabPlan? Lab;
    private readonly StationPlan? _plan;

    public ScriptSequence(ScriptProject project, string station, string serial, CancellationToken token, DebugPoint? debug = null, StationPlan? stationsPlan = null)
    {
        Lab = project.DevicePlan();
        _plan = stationsPlan;
        Route[]? routes = null;
        int? index = null;
        if (stationsPlan?.Digest != null)
        {
            index = stationsPlan.Ids.IndexOf(station) + 1;
            routes = Lab?.Routes.Select(route =>
            {
                var port = stationsPlan.Port(station, route.Role)!;
                return route with { Channel = port.Channel, Resource = port.Resource };
            }).ToArray();
            if (Lab == null && stationsPlan.Port(station, "bench") is { Capacity: > 0 } bench)
                routes = [new("bench", "exchange", bench.Channel, bench.Resource, "")];
        }
        Worker = new ScriptWorker(project, station, serial, token, debug, stationIndex: index, routes: routes);
        try { Next = Request(Worker.First.Next) ?? throw new InvalidDataException("flow.js 没有测试项。"); }
        catch { Worker.Dispose(); throw; }
    }

    private ScriptRequest? Request(string? result)
    {
        if (result == null || result.Length > 2048) throw new InvalidDataException("flow.js 步骤格式错误。");
        if (result == "") return null;
        ScriptRequest? request;
        try { request = JsonSerializer.Deserialize<ScriptRequest>(result, Json); }
        catch (JsonException e) { throw new InvalidDataException("flow.js 测试项字段无效。 " + e.Message, e); }
        static bool Valid(string? name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 64 && !name.Any(char.IsControl);
        if (request == null || !Valid(request.Label) || !Valid(request.Command) || !Valid(request.Item) ||
            !Valid(request.Unit) || !double.IsFinite(request.Low) || !double.IsFinite(request.High) ||
            !double.IsFinite(request.Argument) || request.Low > request.High)
            throw new InvalidDataException("flow.js 项目名称、操作、数值、单位或限值无效。");
        if (request.TimeoutMs is < 1 or > 7500 || request.DelayMs is < 0 or > 7500 ||
            (Lab?.SdkVersion == null && (request.TimeoutMs != 5000 || request.DelayMs != 0)))
            throw new InvalidDataException("flow.js SDK 操作超时或仿真延时无效。");
        if (request.RecipeNumber < 0 || request.RecipeNumber > (Lab?.Sequence.Length ?? 0))
            throw new InvalidDataException("flow.js 序列位置无效。");
        if (Lab != null)
        {
            var route = RouteFor(request);
            if (route.Unit != request.Unit && request.Item == "identity")
                throw new InvalidDataException("flow.js 读数单位与通道不一致。");
        }
        return request;
    }

    public Route RouteFor(ScriptRequest request)
    {
        if (Lab == null) return new("bench", "exchange", "virtual", "bench-{station}", request.Unit);
        var parts = request.Command.Split('.', 2);
        return parts.Length == 2 && parts[1].Length > 0 && Lab.Routes.SingleOrDefault(r => r.Role == parts[0]) is { } route
            ? route : throw new InvalidDataException("flow.js 设备角色未绑定 " + request.Command);
    }

    public static CompiledTestPlan Prepare(TestRegistry registry, string digest, Func<string, CancellationToken, ScriptSequence> sequence,
        string name = "draft", int version = 1, bool debug = false, string? profileHash = null) =>
        PreparePlan(registry, digest, () => new Step(sequence), name, version, debug, profileHash);

    internal static CompiledTestPlan PreparePlan(TestRegistry registry, string digest, Func<ITestStep> step,
        string name, int version, bool debug, string? profileHash, string? imageHash = null, string? packageId = null)
    {
        var type = imageHash == null ? "ate.js" : "ate.csharp";
        registry.Register(new TestStepRegistration(type, 1, [],
            [new("label", TestValueKind.Text), new("command", TestValueKind.Text), new("argument", TestValueKind.Number),
             new("item", TestValueKind.Text), new("raw", TestValueKind.Number), new("value", TestValueKind.Number),
             new("unit", TestValueKind.Text), new("low", TestValueKind.Number), new("high", TestValueKind.Number),
             new("resource", TestValueKind.Text), new("channel", TestValueKind.Text), new("signal", TestValueKind.Text, Required: false),
             new("waitMs", TestValueKind.Number, Unit: "ms"), new("wave", TestValueKind.Artifact, Required: false),
             new("recipeNumber", TestValueKind.Number), new("done", TestValueKind.Boolean)], step,
            RequiredDeviceCapabilities: imageHash == null
                ? new Dictionary<string, string> { ["bench"] = "exchange" } : ManagedRack.Required));
        var parameters = new List<TestParameter>
        {
            new("sourceHash", TestValueKind.Text, Default: TestValue.String(digest)),
            new("project", TestValueKind.Text, Default: TestValue.String(name))
        };
        if (profileHash != null) parameters.Add(new("stationProfileHash", TestValueKind.Text, Default: TestValue.String(profileHash)));
        if (imageHash != null) parameters.Add(new("managedImageHash", TestValueKind.Text, Default: TestValue.String(imageHash)));
        if (packageId != null) parameters.Add(new("packageId", TestValueKind.Text, Default: TestValue.String(packageId)));
        return registry.Compile(new()
        {
            Id = "script-bench", Version = version, Title = (imageHash == null ? "JavaScript / " : "C# / ") + name,
            // The simulated supply stays enabled across points. Run its registered
            // shutdown and independent readback once, after the final step or abort.
            RetainResourcesForRun = imageHash != null,
            RunTimeout = TimeSpan.FromSeconds(debug ? 600 : 30),
            Inputs = parameters,
            Main = new()
            {
                Id = "main", Kind = TestNodeKind.Repeat, Iterations = (imageHash == null ? StepLimit : 3 * StepLimit) + 1,
                Children = [new() { Id = "test", TypeId = type, Timeout = TimeSpan.FromSeconds(debug ? 300 : 10) }],
                Exports = new Dictionary<string, TestExport> { ["done"] = new("test", "done", TestReduction.Last) },
                Until = new(TestPredicateKind.Equal, "done", TestValue.Bool(true)),
                UntilExhausted = TestVerdict.Indeterminate
            }
        });
    }

    private sealed class Step(Func<string, CancellationToken, ScriptSequence> sequence) : ITestStep
    {
        public async Task<TestStepOutput> ExecuteAsync(TestStepContext context, CancellationToken token)
        {
            var station = context.Invocation.StationId;
            token.ThrowIfCancellationRequested();
            return await sequence(station, token).ExecuteAsync(context, token);
        }
    }

    private async Task<TestStepOutput> ExecuteAsync(TestStepContext context, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_pendingError != null) throw new TestStepException("Flow", _pendingError.Message);
        if (++_count > StepLimit) throw new TestStepException("StepLimit", $"flow.js 超过 {StepLimit} 项上限。");
        var request = Next ?? throw new InvalidDataException("流程已结束。");
        StepStarted?.Invoke(request.RecipeNumber);
        var values = new Dictionary<string, TestValue>
        {
            ["command"] = TestValue.String(request.Command), ["argument"] = TestValue.Numeric(request.Argument)
        };
        var route = RouteFor(request);
        var station = context.Invocation.StationId;
        var port = _plan?.Port(station, route.Role) ??
            new InstrumentPort(route.Resource.Replace("{station}", station), route.Channel, InstrumentAccess.Exclusive);
        double raw;
        using (var operation = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            // Debugger pauses and legacy generator calls use the engine's own step budget.
            if (Lab?.SdkVersion != null && !Worker.Debugging) operation.CancelAfter(request.TimeoutMs);
            try
            {
                using var lease = await VirtualLease.EnterAsync(port.LeaseKey, operation.Token, context.Invocation, _plan?.Waiting);
                values["waitMs"] = TestValue.Numeric(lease.WaitMs, "ms");
                var response = await context.DeviceAsync("bench", "exchange", values, operation.Token);
                operation.Token.ThrowIfCancellationRequested();
                raw = response["raw"].Number;
            }
            catch (Exception) when (operation.IsCancellationRequested && !token.IsCancellationRequested)
            {
                throw new TestStepException("Timeout", $"{request.Command} 操作超时 {request.TimeoutMs} ms。");
            }
        }
        if (Lab?.Network != null) values["signal"] = TestValue.String(Lab.Network.Cables.Single(c => c.Role == route.Role).Net);
        values["channel"] = TestValue.String(port.Channel);
        values["resource"] = TestValue.String(port.Resource);
        var computed = Worker.Ask(new("evaluate", Request: request, Raw: raw), token);
        if (computed.Samples is { } samples)
            values["wave"] = await RunData.WriteWaveAsync(context, samples, computed.Period, port.Channel, route.Unit,
                token, context.ArtifactDeviceSource("bench"), computed.Clock, computed.FirstSample);
        double value = computed.Value;
        bool pass = value >= request.Low && value <= request.High;
        // A broken next yield must not erase the measurement we just took.
        try { Next = Request(Worker.Ask(new("advance", Value: value, Pass: pass, Raw: raw), token).Next); }
        catch (InvalidDataException error) { _pendingError = error; }
        token.ThrowIfCancellationRequested();
        values["recipeNumber"] = TestValue.Numeric(request.RecipeNumber);
        values["label"] = TestValue.String(request.Label);
        values["item"] = TestValue.String(request.Item);
        values["raw"] = TestValue.Numeric(raw);
        values["value"] = TestValue.Numeric(value);
        values["unit"] = TestValue.String(request.Unit);
        values["low"] = TestValue.Numeric(request.Low);
        values["high"] = TestValue.Numeric(request.High);
        values["done"] = TestValue.Bool(Next == null && _pendingError == null);
        return new(values, pass ? TestVerdict.Pass : TestVerdict.Fail);
    }

    private bool _disposed;
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Worker.Dispose();
    }
}
