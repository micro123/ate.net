using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using SimpleSharp.Communication;

namespace Ate.Visual;

// One non-overlapping request per sample. Never mix points from separate transactions.
internal sealed class PcsModbus
{
    private readonly PcsInput _input;
    private readonly bool _rtu;
    private readonly int _first;
    private readonly int _length;

    internal PcsModbus(PcsInput input)
    {
        if (!input.Poll || input.Function is not (3 or 4)) throw new InvalidDataException("只支持读取寄存器");
        _input = input;
        _rtu = input.Protocol == PcsProtocol.ModbusRtu;
        _first = input.Points.Min(p => p.Address);
        _length = input.Points.Max(p => p.Address + p.Size / 2) - _first;
    }

    internal static ushort Crc(ReadOnlySpan<byte> bytes)
    {
        int crc = 0xffff;
        foreach (byte b in bytes)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++) crc = (crc & 1) == 1 ? (crc >> 1) ^ 0xa001 : crc >> 1;
        }
        return (ushort)crc;
    }

    internal byte[] Request(ushort transaction)
    {
        var data = new byte[_rtu ? 8 : 12];
        if (!_rtu)
        {
            BinaryPrimitives.WriteUInt16BigEndian(data, transaction);
            data[5] = 6;
        }
        Span<byte> pdu = data.AsSpan(_rtu ? 0 : 6);
        pdu[0] = (byte)_input.UnitId;
        pdu[1] = (byte)_input.Function;
        BinaryPrimitives.WriteUInt16BigEndian(pdu[2..], (ushort)_first);
        BinaryPrimitives.WriteUInt16BigEndian(pdu[4..], (ushort)_length);
        if (_rtu) BinaryPrimitives.WriteUInt16LittleEndian(pdu[6..], Crc(pdu[..6]));
        return data;
    }

    private static async ValueTask Exact(IByteStream link, Memory<byte> buffer, CancellationToken token)
    {
        while (!buffer.IsEmpty)
        {
            int n = await link.ReadAsync(buffer, token);
            if (n == 0) throw new InvalidDataException("寄存器响应提前结束");
            buffer = buffer[n..];
        }
    }

    internal async ValueTask<double[]> Read(IByteStream link, ushort transaction, CancellationToken token)
    {
        await link.WriteAsync(Request(transaction), token);
        int offset = _rtu ? 0 : 6;
        byte[] reply = new byte[offset + 3 + 2 * _length + (_rtu ? 2 : 0)];
        await Exact(link, reply.AsMemory(0, offset + 3), token);
        bool exception = reply[offset + 1] == (_input.Function | 128);
        int bodySize = 3 + (exception ? 0 : 2 * _length);
        if (!_rtu && (BinaryPrimitives.ReadUInt16BigEndian(reply) != transaction ||
            BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(2)) != 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(4)) != bodySize))
            throw new InvalidDataException("Modbus TCP 事务、协议或长度不一致");
        if (reply[offset] != _input.UnitId || !exception &&
            (reply[offset + 1] != _input.Function || reply[offset + 2] != _length * 2))
            throw new InvalidDataException("Modbus 站号、功能码或字节数不一致");
        await Exact(link, reply.AsMemory(offset + 3, bodySize - 3 + (_rtu ? 2 : 0)), token);
        if (_rtu && BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(bodySize)) != Crc(reply.AsSpan(0, bodySize)))
            throw new InvalidDataException("Modbus RTU 校验码错误");
        if (exception) throw new InvalidDataException($"Modbus 异常响应 0x{reply[offset+2]:X2}");
        return _input.Points.Select(p => p.Decode(reply.AsSpan(offset + 3 + 2 * (p.Address - _first)))).ToArray();
    }

    internal async IAsyncEnumerable<PcsFrame> Poll(IByteStream link, double period,
        [EnumeratorCancellation] CancellationToken token = default)
    {
        ushort transaction = 0;
        double gap = _rtu ? _input.Baud > 19200 ? 1.75 : 38500d / _input.Baud : 0;
        var clock = Stopwatch.StartNew();
        double previous = 0, next = gap;
        using var reply = CancellationTokenSource.CreateLinkedTokenSource(token);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            double delay = Math.Max(next, previous + gap) - clock.Elapsed.TotalMilliseconds;
            if (delay > 0) await Task.Delay((int)Math.Ceiling(delay), token);
            reply.CancelAfter(_input.ReplyMs);
            double[] values;
            try { values = await Read(link, ++transaction, reply.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException("等待读寄存器响应超时");
            }
            reply.CancelAfter(Timeout.Infinite);
            previous = clock.Elapsed.TotalMilliseconds;
            next += period;
            yield return new(previous, values);
        }
    }
}
