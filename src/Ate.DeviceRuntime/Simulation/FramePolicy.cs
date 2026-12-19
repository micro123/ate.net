using System.Buffers.Binary;
using System.Text.Json;
using Ate.Devices;
using Ate.Instruments;
using Ate.Scripts;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Communication;

namespace Ate.Simulation;

/// <summary>One exact read per ticket. Scripts cannot select a different endpoint, register range or CAN frame.</summary>
internal sealed class FramePolicy(IByteExchangeService wire, DeviceDomain domain, string id) : IScriptDevicePolicy
{
    private Guid _last;
    private int _transaction;
    private TestValue? _observed;
    public IReadOnlyDictionary<string, string[]> Methods { get; } =
        new Dictionary<string, string[]> { ["transport"] = ["exchange"] };
    public Task<TestDeviceIdentity> IdentifyAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(new TestDeviceIdentity(id, "SIM-" + domain.TemplateName!.ToUpperInvariant(),
            new HashSet<string> { domain.Contract.Methods.Single().Name }, true));
    }
    public Task<bool> VerifySafeStateAsync(CancellationToken token) => Task.FromResult(true);
    public Task<IReadOnlyDictionary<string, TestValue>> CleanupAsync(TestDeviceOperation op, string method,
        IReadOnlyDictionary<string, TestValue> inputs, CancellationToken token) =>
        throw new InvalidOperationException("被动采集设备没有清理命令。");

    public async Task<JsonElement> InvokeAsync(TestDeviceOperation op, int sequence, string alias, string method,
        JsonElement arguments, CancellationToken token)
    {
        if (op.Method != domain.Contract.Methods.Single().Name || sequence != 1 || alias != "transport" || method != "exchange" ||
            arguments.GetArrayLength() != 2) throw new InvalidDataException("仅允许本次模拟读操作。");
        domain.Primitives[0].Form!.Validate(TestValue.Record(op.Inputs));
        var (request, length) = Request(op);
        if (arguments[0].GetArrayLength() != request.Length || arguments[1].GetInt32() != length ||
            !arguments[0].EnumerateArray().Select(v => v.GetByte()).SequenceEqual(request))
            throw new InvalidDataException("地址、指令或字节数与授权不符。");
        op.CheckDispatch();
        var response = await wire.ExchangeAsync(request, length, token);
        if (response.Length != length) throw new InvalidDataException("应答被截断。");
        _observed = TestValue.Record(Decode(op, request, response));
        _last = op.Id;
        return JsonSerializer.SerializeToElement(response.Select(b => (int)b));
    }

    private (byte[] Request, int ResponseLength) Request(TestDeviceOperation op)
    {
        if (domain == FrameDomains.Sensor)
        {
            byte channel = (byte)op.Inputs["channel"].Number;
            return ([0xa5, 0x10, channel, (byte)(0xb5 ^ channel)], 6);
        }
        if (domain == FrameDomains.Can)
        {
            int identifier = (int)op.Inputs["identifier"].Number;
            return ([(byte)(identifier >> 8), (byte)identifier, 8], 11);
        }
        byte unit = (byte)op.Inputs["unit"].Number;
        byte address = (byte)op.Inputs["address"].Number;
        byte count = (byte)op.Inputs["count"].Number;
        byte[] read = [unit, 3, 0, address, 0, count];
        if (domain == FrameDomains.Tcp)
        {
            _transaction = _transaction % 65535 + 1;
            return ([(byte)(_transaction >> 8), (byte)_transaction, 0, 0, 0, 6, ..read], 9 + count * 2);
        }
        ushort crc = TemperatureProbe.Crc(read);
        return ([..read, (byte)crc, (byte)(crc >> 8)], 5 + count * 2);
    }

    private Dictionary<string, TestValue> Decode(TestDeviceOperation op, byte[] request, byte[] response)
    {
        static TestValue Count(int value) => TestValue.Numeric(value, "count");
        if (domain == FrameDomains.Can)
        {
            if (!response.AsSpan(0, 3).SequenceEqual(request)) throw new InvalidDataException("模拟帧标识或长度不符。");
            return new()
            {
                ["identifier"] = op.Inputs["identifier"], ["value"] = Count(response[3 + (int)op.Inputs["offset"].Number]),
                ["data"] = TestValue.List(response.Skip(3).Select(b => Count(b)))
            };
        }
        if (domain == FrameDomains.Sensor)
        {
            if (response[0] != 0x5a || response[1] != 0x10 || response[2] != request[2] || FrameSimulator.Xor(response) != 0)
                throw new InvalidDataException("传感器帧地址或校验错误。");
            return new() { ["voltage"] = TestValue.Numeric(BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(3)) / 1000d, "V") };
        }
        bool tcp = domain == FrameDomains.Tcp;
        int offset = tcp ? 6 : 0;
        if (tcp ? !response.AsSpan(0, 4).SequenceEqual(request.AsSpan(0, 4)) ||
            BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(4)) != response.Length - 6 : TemperatureProbe.Crc(response) != 0)
            throw new InvalidDataException("Modbus 事务头或 CRC 错误。");
        int count = (int)op.Inputs["count"].Number;
        if (response[offset] != request[offset] || response[offset + 1] != 3 || response[offset + 2] != count * 2)
            throw new InvalidDataException("寄存器应答地址、功能码或长度错误。");
        var registers = new TestValue[count];
        for (int i = 0; i < count; i++)
            registers[i] = Count(BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(offset + 3 + 2 * i)));
        return new() { ["first"] = registers[0], ["registers"] = TestValue.List(registers) };
    }

    public void VerifyResult(TestDeviceOperation operation, IReadOnlyDictionary<string, TestValue> result)
    {
        if (_last != operation.Id || _observed == null || !_observed.Equals(TestValue.Record(result)))
            throw new InvalidDataException("本次设备调用缺少帧或与原始数据不符。");
    }
}
