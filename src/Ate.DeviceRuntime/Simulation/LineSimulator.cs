using System.Text;
using System.Text.Json;
using Ate.Devices;
using Ate.DeviceSdk;
using Ate.Scripts;
using SimpleSharp.Communication.Simulation;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Communication;

namespace Ate.Simulation;

// Selection and handover are serialized under the station's resource lease.
internal sealed class LineSimulator
{
    private readonly Dictionary<string, double> _values = new();
    private readonly PeriodicWave[]? _waves;
    internal ModelCapabilities? Model { get; }
    private string? _station;
    private bool _uncertain;
    private readonly bool _refuseRestore;
    internal bool Restoring { get; set; }
    internal long Generation { get; private set; }
    internal bool Enabled { get; private set; }
    internal string Id { get; } = "line-" + Guid.NewGuid().ToString("N");
    internal CommunicationServiceProfile Profile { get; }
    internal LineDefinition Definition { get; }
    internal bool Isolated => _uncertain;
    internal bool Safe => !_uncertain && !Enabled;
    internal void Isolate() => _uncertain = true;

    internal LineSimulator(LineDefinition definition, SimulationLink link, DriverMonitor? monitor, PeriodicWave[]? waves)
    {
        Definition = definition;
        _refuseRestore = link.Fault == "restore";
        Model = definition.Domain.Capabilities(link);
        _waves = monitor == null ? waves ?? [] : null;
        Reset();
        var uart = new ByteSimulator(SimulatedRequests.EachWrite(), async (request, token) =>
        {
            async Task<byte[]> Answer()
            {
                token.ThrowIfCancellationRequested();
                var actual = Execute(request, link.Fault == "stuckon");
                if (link.Fault == "late") await Task.Delay(500, token);
                if (link.Fault == "malformed") actual[^1] = (byte)'?';
                return actual;
            }
            return new(await (monitor == null ? Answer() : monitor.Exchange(request, Answer)));
        });
        Profile = CommunicationServiceProfile.VirtualUart("line.uart", Id, () => uart.CreateStream(),
            false, link.TimeoutMs, baudRate: link.Baud);
    }

    private void Reset()
    {
        foreach (var field in Definition.Registers)
            _values[field.Name] = Definition.Writer(field.Name, Model)?.Initial ?? field.Initial;
    }

    internal void Select(string station)
    {
        if (_uncertain) throw new InvalidDataException("模拟设备状态未确认，无法继续。");
        if (_station == station) return;
        if (!Safe) throw new InvalidDataException("模拟设备未关闭，禁止换站。");
        if (_station != null) { Reset(); Generation++; }
        _station = station;
    }

    internal DeviceExcitation Signal(string role)
    {
        var model = Definition.Sine!;
        var slot = Definition.Waveform == null ? 0 : (int)_values[Definition.Waveform.Register];
        var wave = slot == 0 ? null : _waves?.SingleOrDefault(w => w.Slot == slot)
            ?? throw new InvalidDataException($"未绑定波形槽 {slot}。");
        return new(role, Model?.Id, slot, wave, Enabled, _values[model.Frequency], _values[model.PeakToPeak] / 2,
            Definition.Waveform != null);
    }

    // IByteExchangeService uses exact byte counts. Only the simulated fixture knows its response width.
    internal int ReplyLength(LineAction action) => Payload(action).Length + 1;
    private string Payload(LineAction a) => a.Kind switch
    {
        "read" => Definition.EncodeValue(a, _values[a.Register!], Model),
        "status" => Enabled ? Definition.OnCode : Definition.OffCode,
        _ => ""
    };

    private byte[] Execute(byte[] request, bool stuck)
    {
        if (request.Length is < 2 or > 64 || request[^1] != '\n' || request[..^1].Any(b => b is < 32 or > 126))
            throw new IOException("虚拟设备仅接受单行 ASCII 命令。");
        var line = Encoding.ASCII.GetString(request, 0, request.Length - 1);
        var action = Definition.Actions.SingleOrDefault(a => a.Kind == "write"
            ? line.StartsWith(a.Command, StringComparison.Ordinal) : line == a.Command)
            ?? throw new IOException("设备无法识别命令。");
        Model?.Require(action.Name);
        switch (action.Kind)
        {
            case "on": Enabled = true; break;
            case "off": if (!stuck) Enabled = false; break;
            case "write":
                string text = line[action.Command.Length..];
                double value = Definition.DecodeValue(action, text, Model);
                if (Definition.IsSlot(action) && value != 0 && _waves != null && !_waves.Any(w => w.Slot == value))
                    throw new IOException("波形槽未绑定。");
                if (!Restoring || !_refuseRestore) _values[action.Register!] = value;
                break;
        }
        return Encoding.ASCII.GetBytes(Payload(action) + "\n");
    }
}

// No endpoints or arbitrary byte stream are exposed to the worker. Host cleanup uses the same mapping.
internal sealed class LinePolicy(IByteExchangeService wire, LineSimulator simulator) : IScriptDevicePolicy, IScriptSessionGeneration
{
    private readonly LineDefinition _definition = simulator.Definition;
    private Guid _last;
    private TestValue? _observed;
    public long Generation => simulator.Generation;
    public IReadOnlyDictionary<string, string[]> Methods { get; } =
        new Dictionary<string, string[]> { ["transport"] = ["exchange"] };
    public Task<TestDeviceIdentity> IdentifyAsync(CancellationToken token) => Task.FromResult(
        new TestDeviceIdentity(simulator.Id, _definition.Identity.Id, _definition.Actions.Select(a => a.Name).ToHashSet(), true));
    public Task<bool> VerifySafeStateAsync(CancellationToken token) => Task.FromResult(simulator.Safe);

    internal async Task RestoreAsync(DeviceLeaseCapabilities grant, CancellationToken token)
    {
        if (simulator.Isolated) throw new IOException("设备通信失步，禁止交接。");
        var registers=grant.Restore;
        simulator.Restoring = true;
        try
        {
            async Task ConfirmOff(DeviceOutputControl output)
            {
                var status = _definition.Method(output.Status);
                var reply = await wire.ExchangeAsync(Encoding.ASCII.GetBytes(status.Command+"\n"),simulator.ReplyLength(status),token);
                if (Encoding.ASCII.GetString(reply)!=_definition.OffCode+"\n")
                    throw new IOException("未确认设备输出关闭，禁止交接。");
            }
            if (grant.Output is {} control)
            {
                var disable=_definition.Method(control.Disable);
                var ack=await wire.ExchangeAsync(Encoding.ASCII.GetBytes(disable.Command+"\n"),1,token);
                if (ack.Length!=1 || ack[0]!=10) throw new IOException("关断命令未确认。");
                await ConfirmOff(control);
            }
            if (!simulator.Safe) throw new IOException("设备状态未确认，禁止交接。");
            foreach (var r in registers)
            {
                var write = _definition.Method(r.Write);
                var text = write.Command + _definition.EncodeValue(write, r.Initial, simulator.Model);
                var ack = await wire.ExchangeAsync(Encoding.ASCII.GetBytes(text + "\n"), 1, token);
                if (ack.Length != 1 || ack[0] != 10) throw new IOException("恢复命令未确认。");
            }
            foreach (var r in registers)
            {
                var read = _definition.Method(r.Read);
                var reply = await wire.ExchangeAsync(Encoding.ASCII.GetBytes(read.Command + "\n"), simulator.ReplyLength(read), token);
                if (reply.Length < 2 || reply[^1] != 10 ||
                    _definition.DecodeValue(read, Encoding.ASCII.GetString(reply, 0, reply.Length - 1), simulator.Model) != r.Initial)
                    throw new IOException($"恢复回读不符 {r.Read}，禁止交接。");
            }
            if (grant.Output is {} final && !registers.IsEmpty) await ConfirmOff(final);
        }
        catch { simulator.Isolate(); throw; }
        finally { simulator.Restoring = false; }
    }

    public async Task<JsonElement> InvokeAsync(TestDeviceOperation op, int sequence, string alias, string method,
        JsonElement arguments, CancellationToken token)
    {
        _observed = null;
        var action = _definition.Method(op.Method);
        if (sequence != 1 || alias != "transport" || method != "exchange" || arguments.GetArrayLength() != 1 ||
            arguments[0].ValueKind != JsonValueKind.String || arguments[0].GetString() != Command(action, op.Inputs))
            throw new InvalidDataException("命令与本次方法或参数不符。");
        var (payload, values) = await Send(op, action, op.Inputs, token);
        _last = op.Id;
        _observed = TestValue.Record(values);
        return JsonSerializer.SerializeToElement(payload);
    }

    private string Command(LineAction action, IReadOnlyDictionary<string, TestValue> inputs)
    {
        simulator.Model?.Require(action.Name);
        return action.Kind == "write"
            ? action.Command + _definition.EncodeValue(action, inputs[action.Register!].Number, simulator.Model)
            : action.Command;
    }

    public void VerifyResult(TestDeviceOperation operation, IReadOnlyDictionary<string, TestValue> result)
    {
        if (_last != operation.Id || _observed == null || !_observed.Equals(TestValue.Record(result)))
            throw new InvalidDataException("设备返回结果与本次通信不符。");
    }

    public async Task<IReadOnlyDictionary<string, TestValue>> CleanupAsync(TestDeviceOperation op, string method,
        IReadOnlyDictionary<string, TestValue> inputs, CancellationToken token)
    {
        var action = _definition.Method(method);
        if (action.Kind is not ("off" or "status") || op.Method != method || inputs.Count != 0)
            throw new InvalidDataException("清理只允许关闭和状态回读。");
        var (_, result) = await Send(op, action, inputs, token);
        if (action.Kind == "status" && result["enabled"].Boolean) simulator.Isolate();
        return result;
    }

    private async Task<(string, Dictionary<string, TestValue>)> Send(TestDeviceOperation op, LineAction action,
        IReadOnlyDictionary<string, TestValue> inputs, CancellationToken token)
    {
        if (simulator.Isolated) throw new IOException("通信已失步，不能继续发送命令。");
        var bytes = Encoding.ASCII.GetBytes(Command(action, inputs) + "\n");
        int length = simulator.ReplyLength(action);
        op.CheckDispatch();
        try
        {
            var reply = await wire.ExchangeAsync(bytes, length, token);
            if (reply.Length != length || reply[^1] != 10 || reply[..^1].Any(b => b is < 32 or > 126))
                throw new IOException("行应答格式错误。");
            string text = Encoding.ASCII.GetString(reply, 0, reply.Length - 1);
            var result = new Dictionary<string, TestValue>();
            switch (action.Kind)
            {
                case "read":
                    var field = _definition.Register(action.Register!);
                    double value = _definition.DecodeValue(action, text, simulator.Model);
                    result.Add(field.Name, TestValue.Numeric(value, field.Unit));
                    break;
                case "status":
                    if (text != _definition.OnCode && text != _definition.OffCode) throw new IOException("未识别的状态码。");
                    result.Add("enabled", TestValue.Bool(text == _definition.OnCode));
                    break;
                default:
                    if (text.Length != 0) throw new IOException("模拟设备未确认写入。");
                    break;
            }
            return (text, result);
        }
        catch { simulator.Isolate(); throw; }
    }
}
