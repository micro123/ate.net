using System.Buffers.Binary;
using System.Net;
using SimpleSharp.Communication.Simulation;
using Ate.Devices;
using SimpleSharp.TestEngine.Communication;

namespace Ate.Simulation;

/// <summary>Passive read-only devices. Only the TCP fixture owns a loopback listener.</summary>
internal sealed class FrameSimulator : IAsyncDisposable
{
    internal readonly string Id = Guid.NewGuid().ToString("N");
    internal CommunicationServiceProfile Profile { get; }
    private readonly DeviceDomain _domain;
    private readonly DriverMonitor? _monitor;
    private readonly string _fault;
    private readonly LoopbackServer? _server;

    internal FrameSimulator(DeviceDomain domain, SimulationLink link, DriverMonitor? monitor)
    {
        _domain = domain;
        _monitor = monitor;
        _fault = link.Fault;
        bool tcp = domain == FrameDomains.Tcp;
        var protocol = new ByteSimulator(tcp ? SimulatedRequests.Fixed(12) : SimulatedRequests.EachWrite(),
            async (request, token) => new(await Exchange(request, token), PrefixBytes: tcp ? 3 : 0,
                Disconnect: tcp && _fault == "short"));
        if (tcp)
        {
            _server = protocol.Listen();
            try
            {
                Profile = CommunicationServiceProfile.Tcp("frame.tcp", IPAddress.Loopback, _server.Port, false, link.TimeoutMs);
            }
            catch { _server.DisposeAsync().AsTask().GetAwaiter().GetResult(); throw; }
        }
        else Profile = domain == FrameDomains.Can
            ? CommunicationServiceProfile.InMemory("frame.memory", Id, () => protocol.CreateStream(), link.TimeoutMs)
            : CommunicationServiceProfile.VirtualUart("frame.uart", Id, () => protocol.CreateStream(),
                false, link.TimeoutMs, baudRate:link.Baud);
    }

    private Task<byte[]> Exchange(byte[] request, CancellationToken token)
    {
        Task<byte[]> Reply()
        {
            token.ThrowIfCancellationRequested();
            var response = _domain == FrameDomains.Can ? Can(request) :
                _domain == FrameDomains.Sensor ? Sensor(request) : Registers(request);
            return Task.FromResult(_fault == "short" ? response[..^1] : response);
        }
        return _monitor == null ? Reply() : _monitor.Exchange(request, Reply);
    }

    private byte[] Registers(ReadOnlySpan<byte> request)
    {
        bool tcp = _domain == FrameDomains.Tcp;
        if (tcp ? request.Length != 12 || BinaryPrimitives.ReadUInt32BigEndian(request[2..]) != 6 :
            request.Length != 8 || TemperatureProbe.Crc(request) != 0) throw new IOException("无效寄存器帧。");
        int start = tcp ? 6 : 0;
        var command = request.Slice(start, 6);
        int unit = command[0], address = command[3], count = command[5];
        if (unit is < 1 or > 4 || command[1] != 3 || command[2] != 0 || command[4] != 0 ||
            count is < 1 or > 8 || address + count > 16) throw new IOException("无效寄存器范围。");
        var response = new byte[(tcp ? 9 : 5) + count * 2];
        if (tcp)
        {
            request[..2].CopyTo(response);
            if (_fault == "transaction") response[1] ^= 1;
            response[5] = (byte)(response.Length - 6);
        }
        var data = response.AsSpan(start);
        data[0] = (byte)(_fault == "address" ? unit + 1 : unit);
        data[1] = 3;
        data[2] = (byte)(count * 2 + (_fault == "length" ? 1 : 0));
        for (int i = 0; i < count; i++)
            BinaryPrimitives.WriteUInt16BigEndian(data[(3 + 2 * i)..], (ushort)(unit * 1000 + address + i));
        if (!tcp)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data[^2..], TemperatureProbe.Crc(data[..^2]));
            if (_fault == "crc") response[^1] ^= 1;
        }
        return response;
    }

    private byte[] Can(byte[] request)
    {
        if (request is not [1, >= 0x80 and <= 0x8f, 8]) throw new IOException("未登记的 CAN 模拟帧。");
        var frame = new byte[11];
        request.CopyTo(frame, 0);
        if (_fault == "address") frame[1] ^= 1;
        if (_fault == "length") frame[2]--;
        for (int i = 0; i < 8; i++) frame[i + 3] = (byte)(request[1] + i);
        return frame;
    }

    private byte[] Sensor(byte[] request)
    {
        if (request is not [0xa5, 0x10, >= 1 and <= 4, _] || Xor(request) != 0) throw new IOException("无效传感器请求。");
        byte[] reply = [0x5a, 0x10, request[2], 0, 0, 0];
        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(3), (ushort)(2500 + 100 * request[2]));
        if (_fault == "address") reply[2] ^= 1;
        reply[5] = Xor(reply);
        if (_fault == "checksum") reply[5] ^= 1;
        return reply;
    }

    internal static byte Xor(ReadOnlySpan<byte> bytes)
    {
        byte check = 0;
        foreach (var value in bytes) check ^= value;
        return check;
    }

    public ValueTask DisposeAsync() => _server?.DisposeAsync() ?? ValueTask.CompletedTask;
}
