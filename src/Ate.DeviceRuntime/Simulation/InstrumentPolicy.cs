using System.Globalization;
using System.Text.Json;
using Ate.Devices;
using Ate.Instruments;
using Ate.Scripts;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Communication;

namespace Ate.Simulation;

/// <summary>The command and the complete public result are independently derived from the admitted operation.</summary>
internal sealed class InstrumentPolicy(ITestServiceResolver resolver, DeviceDomain domain, string model, string id)
    : IScriptDevicePolicy
{
    private readonly IScpiService _scpi = resolver.Get<IScpiService>("scpi");
    private Guid _last;
    private TestValue? _observed;
    public IReadOnlyDictionary<string, string[]> Methods { get; } = new Dictionary<string, string[]>
        { ["scpi"] = domain.Cleanup == null ? ["query"] : ["command", "query"] };

    public async Task<TestDeviceIdentity> IdentifyAsync(CancellationToken token)
    {
        if (await _scpi.QueryAsync("*IDN?", token) != $"ATE,{model},{id},1")
            throw new InvalidDataException("模拟仪器型号或身份不符。");
        return new(model.ToLowerInvariant() + ":" + id, model, domain.Contract.Methods.Select(m => m.Name).ToHashSet(), true);
    }

    public async Task<bool> VerifySafeStateAsync(CancellationToken token)
    {
        if (domain.Cleanup == null) return true;
        string query = domain == StandardDomains.Current || domain == StandardDomains.Ac ? "OUTP?" : domain == StandardDomains.Thermostat ? "CTRL?" :
            domain == StandardDomains.Matrix ? "ROUT:ADDR?" : "RELAY?";
        return await _scpi.QueryAsync(query, token) == "0";
    }

    private static string Header(IReadOnlyDictionary<string, TestValue> inputs)
    {
        var clock = inputs["timebase"].Fields;
        return FormattableString.Invariant($"{inputs["channel"].Text},{clock["count"].Number},{clock["interval"].Number},{inputs["coupling"].Text}");
    }

    private static string Command(TestDeviceOperation op) => op.Method switch
    {
        AcVoltageSource.Set => "VOLT " + op.Inputs["voltage"].Number.ToString("R", CultureInfo.InvariantCulture),
        AcVoltageSource.Frequency => "FREQ " + op.Inputs["frequency"].Number.ToString("R", CultureInfo.InvariantCulture),
        AcVoltageSource.Read => "READ:AC?",
        CurrentSource.Set => "CURR " + op.Inputs["current"].Number.ToString("R", CultureInfo.InvariantCulture),
        CurrentSource.Enable => "OUTP ON",
        CurrentSource.Disable => "OUTP OFF",
        CurrentSource.Read => "READ:CURR?",
        TemperatureController.Set => "TEMP " + op.Inputs["target"].Number.ToString("R", CultureInfo.InvariantCulture),
        TemperatureController.Enable => "CTRL ON",
        TemperatureController.Disable => "CTRL OFF",
        TemperatureController.Read => "READ:TEMP?",
        Relay.Set => op.Inputs["closed"].Boolean ? "RELAY ON" : "RELAY OFF",
        Relay.Open => "RELAY OFF",
        Relay.Read => "RELAY?",
        SwitchMatrix.Select => FormattableString.Invariant($"ROUT:CLOS {op.Inputs["route"].Fields["row"].Number},{op.Inputs["route"].Fields["column"].Number}"),
        SwitchMatrix.Open => "ROUT:OPEN:ALL",
        SwitchMatrix.Read => "ROUT:ADDR?",
        "measureVoltage" => "MEAS:VOLT?",
        "measureCurrent" => "MEAS:CURR?",
        "measurePower" => "MEAS:POW?",
        "capture" => "WAV:DATA? " + Header(op.Inputs),
        _ => throw new InvalidDataException("未知仪器方法。")
    };

    private static double Number(string text)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) || !double.IsFinite(n))
            throw new InvalidDataException("仪器返回非有限数值或无效字符。");
        return n;
    }
    private static TestValue Flag(string value) => value is "0" or "1" ? TestValue.Bool(value == "1") :
        throw new InvalidDataException("仪器返回无效状态。");

    private static Dictionary<string, TestValue> Decode(TestDeviceOperation op, string reply)
    {
        var fields = reply.Split(',');
        switch (op.Method)
        {
            case AcVoltageSource.Read when fields.Length == 3:
                return new() { ["voltage"] = TestValue.Numeric(Number(fields[0]), "V"),
                    ["frequency"] = TestValue.Numeric(Number(fields[1]), "Hz"), ["enabled"] = Flag(fields[2]) };
            case CurrentSource.Read when fields.Length == 2:
                return new() { ["current"] = TestValue.Numeric(Number(fields[0]), "A"), ["enabled"] = Flag(fields[1]) };
            case TemperatureController.Read when fields.Length == 2:
                return new() { ["temperature"] = TestValue.Numeric(Number(fields[0]), "degC"), ["enabled"] = Flag(fields[1]) };
            case Relay.Read:
                return new() { ["closed"] = Flag(reply) };
            case SwitchMatrix.Read:
                var address = Number(reply);
                if (!double.IsInteger(address) || address != 0 && ((int)address / 100 is < 1 or > 4 || address % 100 is < 1 or > 8))
                    throw new InvalidDataException("开关矩阵返回无效通路。");
                return new() { ["address"] = TestValue.Numeric(address, "index"), ["closed"] = TestValue.Bool(address != 0) };
            case "measureVoltage":
                return new() { ["voltage"] = TestValue.Numeric(Number(reply), "V") };
            case "measureCurrent":
                return new() { ["current"] = TestValue.Numeric(Number(reply), "A") };
            case "measurePower" when fields.Length == 3:
                var v = Number(fields[0]);
                var a = Number(fields[1]);
                var w = Number(fields[2]);
                if (Math.Abs(w - v * a) > 1e-9) throw new InvalidDataException("模拟功率帧不一致。");
                return new() { ["reading"] = TestValue.Record(new Dictionary<string, TestValue>
                    { ["voltage"] = TestValue.Numeric(v, "V"), ["current"] = TestValue.Numeric(a, "A"), ["watts"] = TestValue.Numeric(w, "W") }) };
            case "capture":
                var spec = StandardDomains.Sampling(op.Inputs);
                if (fields.Length != spec.Count + 4 || !reply.StartsWith(Header(op.Inputs) + ",", StringComparison.Ordinal))
                    throw new InvalidDataException("波形通道、点数、间隔或耦合与请求不符。");
                return new() { ["samples"] = TestValue.List(fields.Skip(4).Select(s => TestValue.Numeric(Number(s), "V"))) };
            default: throw new InvalidDataException("仪器应答字段不完整。");
        }
    }

    private async Task<string?> Exchange(TestDeviceOperation op, string command, CancellationToken token)
    {
        op.CheckDispatch();
        string? reply = null;
        if (command.Contains('?'))
            reply = await _scpi.QueryAsync(command, token);
        else
        {
            await _scpi.CommandAsync(command, token);
            op.CheckDispatch();
            if (await _scpi.QueryAsync("*OPC?", token) != "1") throw new IOException("模拟仪器未确认写入。");
        }
        _observed = TestValue.Record(reply == null ? new Dictionary<string, TestValue>() : Decode(op, reply));
        _last = op.Id;
        return reply;
    }

    public async Task<JsonElement> InvokeAsync(TestDeviceOperation op, int sequence, string alias, string method,
        JsonElement arguments, CancellationToken token)
    {
        var expected = Command(op);
        if (sequence != 1 || alias != "scpi" || method != (expected.Contains('?') ? "query" : "command") ||
            arguments.GetArrayLength() != 1 || arguments[0].GetString() is not { } line)
            throw new InvalidDataException("未授权的仪器通信。");
        // The JavaScript and .NET spellings of a small exponent can differ. Dispatch only the canonical command.
        if (line != expected && !(op.Method is CurrentSource.Set or TemperatureController.Set or AcVoltageSource.Set or AcVoltageSource.Frequency &&
            line.StartsWith(expected[..5], StringComparison.Ordinal) && Number(line[5..]) == Number(expected[5..])))
            throw new InvalidDataException("指令与本次设备方法及参数不符。");
        return JsonSerializer.SerializeToElement(await Exchange(op, expected, token));
    }

    public void VerifyResult(TestDeviceOperation op, IReadOnlyDictionary<string, TestValue> result)
    {
        if (op.Id != _last || _observed == null || !_observed.Equals(TestValue.Record(result)))
            throw new InvalidDataException("未完成对应通信或脚本返回与实测应答不一致。");
    }

    public async Task<IReadOnlyDictionary<string, TestValue>> CleanupAsync(TestDeviceOperation op, string method,
        IReadOnlyDictionary<string, TestValue> inputs, CancellationToken token)
    {
        if (domain.Cleanup == null || !op.Cleanup || op.Method != method || inputs.Count != 0 ||
            method is not (CurrentSource.Disable or CurrentSource.Read or AcVoltageSource.Read or TemperatureController.Disable or
                TemperatureController.Read or Relay.Open or Relay.Read or SwitchMatrix.Open or SwitchMatrix.Read))
            throw new InvalidOperationException("清理只允许受信关断与回读。");
        await Exchange(op, Command(op), token);
        return _observed!.Fields;
    }
}
