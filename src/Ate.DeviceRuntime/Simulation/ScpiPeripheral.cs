using System.Globalization;
using System.Text.Json;
using Ate.Power;
using Ate.Scripts;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Communication;

namespace Ate.Simulation;

// Every line is selected by a trusted operation contract. Drivers cannot issue arbitrary commands.
internal sealed class ScpiPeripheral(ITestServiceResolver services, string simulator, bool load,
    Action<CommunicationTrace> trace) : IScriptDevicePolicy
{
    private readonly IScpiService _bus = services.Get<IScpiService>("scpi");
    private readonly string _model = load ? "SIM-LOAD" : "SIM-DMM";
    private Guid _last;
    private int _sequence;
    private double _reading;
    private bool _enabled;
    public IReadOnlyDictionary<string, string[]> Methods { get; } =
        new Dictionary<string, string[]> { ["scpi"] = load ? ["command", "queryNumber"] : ["queryNumber"] };

    public async Task<TestDeviceIdentity> IdentifyAsync(CancellationToken token)
    {
        if (await _bus.QueryAsync("*IDN?", token) != $"ATE,{_model},{simulator},1")
            throw new InvalidDataException("模拟仪器身份不符。");
        var contract = load ? ElectronicLoad.Contract : DcMultimeter.Contract;
        return new(_model.ToLowerInvariant() + ":" + simulator, _model, contract.Methods.Select(m => m.Name).ToHashSet(), true);
    }
    public async Task<bool> VerifySafeStateAsync(CancellationToken token) => !load || await _bus.QueryAsync("INP?", token) == "0";

    private static bool Authorized(TestDeviceOperation op, int seq, string method, string text) => op.Method switch
    {
        ElectronicLoad.Set => method == "command" && seq == 1 && text.StartsWith("CURR ", StringComparison.Ordinal) &&
            double.TryParse(text.AsSpan(5), NumberStyles.Float, CultureInfo.InvariantCulture, out double current) &&
            current is >= 0 and <= 5 && current == op.Inputs["current"].Number,
        ElectronicLoad.Enable => method == "command" && seq == 1 && text == "INP ON",
        ElectronicLoad.Disable => method == "command" && seq == 1 && text == "INP OFF",
        ElectronicLoad.Read => method == "queryNumber" &&
            (seq == 1 && text == "MEAS:CURR?" || seq == 2 && text == "INP?"),
        DcMultimeter.Voltage => method == "queryNumber" && seq == 1 && text == "MEAS:VOLT?",
        DcMultimeter.Current => method == "queryNumber" && seq == 1 && text == "MEAS:CURR?",
        _ => false
    };

    public async Task<JsonElement> InvokeAsync(TestDeviceOperation operation, int sequence, string alias, string method,
        JsonElement arguments, CancellationToken token)
    {
        if (alias != "scpi" || arguments.GetArrayLength() != 1 || arguments[0].GetString() is not { } text ||
            !Authorized(operation, sequence, method, text))
            throw new InvalidDataException("指令与已授权的设备方法不符。");
        operation.CheckDispatch();
        try
        {
            JsonElement result;
            if (method == "command")
            {
                await _bus.CommandAsync(text, token);
                operation.CheckDispatch();
                if (await _bus.QueryAsync("*OPC?", token) != "1") throw new IOException("模拟负载未确认完成。");
                result = JsonSerializer.SerializeToElement<object?>(null);
            }
            else
            {
                var value = await _bus.QueryNumberAsync(text, token);
                if (!double.IsFinite(value) || sequence == 2 && value is not (0 or 1)) throw new InvalidDataException("无效的模拟应答。");
                if (sequence == 1) _reading = value;
                else _enabled = value == 1;
                result = JsonSerializer.SerializeToElement(value);
            }
            _last = operation.Id;
            _sequence = sequence;
            trace(new(operation.Id, sequence, method, method == "command" ? "Sent" : "Response"));
            return result;
        }
        catch { trace(new(operation.Id, sequence, method, "Unknown")); throw; }
    }

    public void VerifyResult(TestDeviceOperation operation, IReadOnlyDictionary<string, TestValue> result)
    {
        if (operation.Id != _last || _sequence != (operation.Method == ElectronicLoad.Read ? 2 : 1) ||
            operation.Method == ElectronicLoad.Read && (result["current"].Number != _reading || result["enabled"].Boolean != _enabled) ||
            operation.Method == DcMultimeter.Voltage && result["voltage"].Number != _reading ||
            operation.Method == DcMultimeter.Current && result["current"].Number != _reading)
            throw new InvalidDataException("方法没有完成约定的通信，或返回值与实测值不符。");
    }

    public async Task<IReadOnlyDictionary<string, TestValue>> CleanupAsync(TestDeviceOperation operation, string method,
        IReadOnlyDictionary<string, TestValue> inputs, CancellationToken token)
    {
        if (!load) throw new InvalidOperationException("万用表没有受信清理操作。");
        Task<JsonElement> Send(int index, string verb, string text) =>
            InvokeAsync(operation, index, "scpi", verb, JsonSerializer.SerializeToElement(new[] { text }), token);
        Dictionary<string, TestValue> result = [];
        switch (method)
        {
            case ElectronicLoad.Disable:
                await Send(1, "command", "INP OFF");
                break;
            case ElectronicLoad.Read:
                result["current"] = TestValue.Numeric((await Send(1, "queryNumber", "MEAS:CURR?")).GetDouble(), "A");
                result["enabled"] = TestValue.Bool((await Send(2, "queryNumber", "INP?")).GetDouble() == 1);
                break;
            default: throw new InvalidOperationException("清理仅允许关闭负载和核验。");
        }
        return result;
    }
}
