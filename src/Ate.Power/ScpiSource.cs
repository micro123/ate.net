using System.Globalization;
using System.Text.Json;
using Ate.Scripts;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Communication;

namespace Ate.Power;

public sealed record CommunicationTrace(Guid OperationId, int Sequence, string Method, string Outcome);

/// <summary>Trusted, simulator-specific policy. Only a verified simulated source can be controlled.</summary>
public sealed class ScpiSource(ITestServiceResolver services, string simulatorId, Action<CommunicationTrace> observe,
    bool synchronizeWrites = false) : IScriptDevicePolicy
{
    private readonly IScpiService _scpi = services.Get<IScpiService>("scpi");
    public static readonly TestServiceRequirement Requirement = new("scpi", CommunicationServices.Scpi);
    public IReadOnlyDictionary<string, string[]> Methods { get; } = new Dictionary<string, string[]>
        { ["scpi"] = ["command", "query", "queryNumber"] };

    public async Task<TestDeviceIdentity> IdentifyAsync(CancellationToken token)
    {
        if (await _scpi.QueryAsync("*IDN?", token) != "ATE,SIM-DC," + simulatorId + ",1")
            throw new InvalidDataException("模拟电源身份不匹配。");
        return new("sim-dc:" + simulatorId, "SIM-DC", VoltageSource.Contract.Methods.Select(m => m.Name).ToHashSet(), true);
    }
    public async Task<bool> VerifySafeStateAsync(CancellationToken token) =>
        await _scpi.QueryAsync("OUTP?", token) == "0";

    private Guid _observed;
    private int _count;
    private double _voltage;
    private bool _enabled;

    public void VerifyResult(TestDeviceOperation operation, IReadOnlyDictionary<string, TestValue> result)
    {
        bool reading = operation.Method == VoltageSource.Readback;
        if (_observed != operation.Id || _count != (reading ? 2 : 1) ||
            reading && (result["reading"].Fields["voltage"].Number != _voltage ||
                        result["reading"].Fields["enabled"].Boolean != _enabled))
            throw new InvalidDataException("驱动未执行约定的通信操作，或回读值与设备应答不符。");
    }

    private static bool AllowedSetting(string command, double expected) =>
        command.StartsWith("VOLT ", StringComparison.Ordinal) &&
        double.TryParse(command.AsSpan(5), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) &&
        value is >= 0 and <= 30 && value == expected;

    public async Task<JsonElement> InvokeAsync(TestDeviceOperation context, int sequence, string alias, string method,
        JsonElement arguments, CancellationToken token)
    {
        if (alias != "scpi" || arguments.GetArrayLength() != 1 || arguments[0].GetString() is not { } text ||
            !(context.Method switch
            {
                VoltageSource.SetVoltage => method == "command" && sequence == 1 && AllowedSetting(text, context.Inputs["voltage"].Number),
                VoltageSource.EnableOutput => method == "command" && sequence == 1 && text == "OUTP ON",
                VoltageSource.DisableOutput => method == "command" && sequence == 1 && text == "OUTP OFF",
                VoltageSource.Readback => method is "query" or "queryNumber" &&
                    (sequence == 1 && text == "MEAS:VOLT?" || sequence == 2 && text == "OUTP?"),
                _ => false
            }))
            throw new InvalidDataException("模拟电源不支持该指令或参数。");
        context.CheckDispatch();
        try
        {
            JsonElement result;
            if (method == "command")
            {
                await _scpi.CommandAsync(text, token);
                // A coupled simulator can be observed over a different socket by an independent meter.
                if (synchronizeWrites)
                {
                    context.CheckDispatch();
                    if (await _scpi.QueryAsync("*OPC?", token) != "1")
                        throw new InvalidDataException("模拟电源未确认操作完成。");
                }
                result = JsonSerializer.SerializeToElement<object?>(null);
            }
            else if (method == "query") result = JsonSerializer.SerializeToElement(await _scpi.QueryAsync(text, token));
            else result = JsonSerializer.SerializeToElement(await _scpi.QueryNumberAsync(text, token));
            if (context.Method == VoltageSource.Readback)
            {
                double number = method == "query" ? double.Parse(result.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture) : result.GetDouble();
                if (!double.IsFinite(number) || sequence == 2 && number is not (0 or 1)) throw new InvalidDataException("无效的模拟器应答。");
                if (sequence == 1) _voltage = number;
                else _enabled = number == 1;
            }
            _observed = context.Id;
            _count = sequence;
            observe(new(context.Id, sequence, method, method == "command" ? "Sent" : "Response"));
            return result;
        }
        catch { observe(new(context.Id, sequence, method, "Unknown")); throw; }
    }

    public Task<IReadOnlyDictionary<string, TestValue>> CleanupAsync(TestDeviceOperation context, string operation,
        IReadOnlyDictionary<string, TestValue> inputs, CancellationToken token) =>
        operation is VoltageSource.DisableOutput or VoltageSource.Readback
            ? ExecuteAsync(context, operation, inputs, token) : throw new InvalidOperationException("非清理方法。");

    internal async Task<IReadOnlyDictionary<string, TestValue>> ExecuteAsync(TestDeviceOperation context, string operation,
        IReadOnlyDictionary<string, TestValue> inputs, CancellationToken token)
    {
        Task<JsonElement> Send(int seq, string method, string text) =>
            InvokeAsync(context, seq, "scpi", method, JsonSerializer.SerializeToElement(new[] { text }), token);
        if (operation == VoltageSource.Readback)
        {
            double voltage = (await Send(1, "queryNumber", "MEAS:VOLT?")).GetDouble();
            double state = (await Send(2, "queryNumber", "OUTP?")).GetDouble();
            if (state is not (0 or 1)) throw new InvalidDataException("无效的输出状态。");
            return new Dictionary<string, TestValue>
            {
                ["reading"] = TestValue.Record(new Dictionary<string, TestValue>
                    { ["voltage"] = TestValue.Numeric(voltage, "V"), ["enabled"] = TestValue.Bool(state == 1) })
            };
        }
        await Send(1, "command", operation switch
        {
            VoltageSource.SetVoltage => "VOLT " + inputs["voltage"].Number.ToString("R", CultureInfo.InvariantCulture),
            VoltageSource.EnableOutput => "OUTP ON",
            VoltageSource.DisableOutput => "OUTP OFF",
            _ => throw new InvalidOperationException("未知的电源操作。")
        });
        return new Dictionary<string, TestValue>();
    }
}

public sealed class ManagedScpiSource(TestServicePlan plan, Func<ITestServiceResolver, ScpiSource> create)
    : ITestEngineExtension, ITestDeviceProvider
{
    public TestExtensionId Identity => new("managed.scpi", 1);
    public void Register(TestExtensionBuilder builder) =>
        builder.ImplementDeviceInterface(Identity.Id, 1, VoltageSource.Contract.Identity,
            VoltageSource.Contract.Methods.Select(m => m.Name), _ => this);

    public async Task<ITestDeviceSession> OpenAsync(TestDeviceDefinition definition, CancellationToken token)
    {
        var scope = await plan.OpenAsync(token);
        try
        {
            var source = create(scope);
            return new Session(scope, source, await source.IdentifyAsync(token));
        }
        catch (Exception opening)
        {
            try { await scope.DisposeAsync(); }
            catch (Exception close) { throw new AggregateException(opening, close); }
            throw;
        }
    }
    private sealed class Session(TestServiceScope scope, ScpiSource source, TestDeviceIdentity identity) : ITestScopedDeviceSession
    {
        public TestDeviceIdentity Identity => identity;
        public Task<bool> VerifySafeStateAsync(CancellationToken token) => source.VerifySafeStateAsync(token);
        public Task<IReadOnlyDictionary<string, TestValue>> ExecuteAsync(TestDeviceOperation context, string operation,
            IReadOnlyDictionary<string, TestValue> inputs, CancellationToken token) =>
            source.ExecuteAsync(context, operation, inputs, token);
        public ValueTask DisposeAsync() => scope.DisposeAsync();
    }
}
