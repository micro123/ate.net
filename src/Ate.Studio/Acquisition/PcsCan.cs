using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Ate.Visual;

// Classic CAN. One complete set of the mapped identifiers forms one PCS sample.
internal sealed class PcsCan(PcsCase c)
{
    private readonly Dictionary<uint, int[]> _fields = c.Input!.Points.Select((p, i) => (p.Frame, Index: i))
        .GroupBy(p => p.Frame).ToDictionary(g => g.Key, g => g.Select(p => p.Index).ToArray());
    private readonly HashSet<uint> _seen = [];
    private readonly double[] _raw = new double[c.Input!.Points.Length];
    private double _first;

    internal PcsFrame? Accept(double time, uint frame, ReadOnlySpan<byte> data)
    {
        if (!_fields.TryGetValue(frame, out var indexes)) return null;
        if (_seen.Count == 0) _first = time;
        if (!_seen.Add(frame)) throw new InvalidDataException($"CAN 帧 {frame:X} 重复，上一组记录未收齐");
        if (!double.IsFinite(time) || time < _first || time - _first > c.PeriodMs * c.Input!.TolerancePercent / 100 + 1e-7)
            throw new InvalidDataException("同组 CAN 帧的接收时间错位");
        foreach (int i in indexes)
        {
            var p = c.Input!.Points[i];
            if (p.Address + p.Size > data.Length) throw new InvalidDataException($"{p.Channel} 超出 CAN 数据长度");
            _raw[i] = p.Decode(data[p.Address..]);
        }
        if (_seen.Count != _fields.Count) return null;
        _seen.Clear();
        return new(_first, _raw);
    }

    internal static async Task<PcsCapture> Replay(PcsPlan plan, PcsCase c, string file, string bus,
        CancellationToken token, Action<PcsProgress>? progress = null)
    {
        if (c.Input?.Protocol != PcsProtocol.SocketCan || !ValidBus(bus))
            throw new InvalidDataException("请填写日志中的 CAN 接口名称");
        c.Validate(plan);
        using var stream = File.OpenRead(file);
        if (stream.Length > 256_000_000) throw new InvalidDataException("CAN 日志超过 256 MB，请按工况拆分");
        string hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
        stream.Position = 0;
        var rows = new PcsCan(c).Lines(stream, bus);
        var cap = await PcsRecorder.Record(plan, c, "文件回放", rows, token, progress);
        return cap with { SourceHash = hash };
    }

    private async IAsyncEnumerable<PcsFrame> Lines(Stream stream, string bus,
        [EnumeratorCancellation] CancellationToken token = default)
    {
        using var reader = new StreamReader(stream);
        int index = 0;
        byte[] data = new byte[8];
        while (await reader.ReadLineAsync(token) is { } line)
        {
            ++index;
            if (string.IsNullOrWhiteSpace(line)) continue;
            string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 3 && parts[1] != bus) continue;
            int delimiter = parts.Length == 3 ? parts[2].IndexOf('#') : -1;
            if (delimiter is not (3 or 8) || !parts[0].StartsWith('(') || !parts[0].EndsWith(')') ||
                !double.TryParse(parts[0].AsSpan(1,parts[0].Length-2), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) ||
                !uint.TryParse(parts[2].AsSpan(0,delimiter),NumberStyles.HexNumber,CultureInfo.InvariantCulture, out uint id) ||
                id > (delimiter == 3 ? 0x7ff : 0x1fffffff))
                throw new InvalidDataException($"第 {index} 行需要 candump -L 格式的经典 CAN 帧");
            uint key = id | (delimiter == 8 ? 0x80000000u : 0u);
            if (!_fields.ContainsKey(key)) continue;
            if (Convert.FromHexString(parts[2].AsSpan(delimiter+1), data, out _, out int bytes) != System.Buffers.OperationStatus.Done)
                throw new InvalidDataException($"第 {index} 行 CAN 数据格式或长度错误");
            if (Accept(seconds * 1000, key, data.AsSpan(0,bytes)) is { } row) yield return row;
        }
    }

    private static bool ValidBus(string name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 15 &&
        name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.');

    internal static async Task<PcsCapture> Acquire(PcsPlan plan, PcsCase c, string bus, CancellationToken token,
        Action<PcsProgress>? progress)
    {
        if (!OperatingSystem.IsLinux() || !Environment.Is64BitProcess)
            throw new InvalidDataException("直接接收 SocketCAN 需要 64 位 Linux，其他平台请回放 candump 日志");
        if (!ValidBus(bus)) throw new InvalidDataException("请填写现有 CAN 接口名称");
        string source = bus.StartsWith("vcan", StringComparison.Ordinal) || bus.StartsWith("vxcan", StringComparison.Ordinal)
            ? "回环" : "设备记录";
        return await Task.Run(() => PcsRecorder.Record(plan, c, source, new PcsCan(c).Listen(bus), token, progress), token);
    }

    // The native reader runs on the recorder worker and checks cancellation at least every 50 ms.
    private async IAsyncEnumerable<PcsFrame> Listen(string bus, [EnumeratorCancellation] CancellationToken token = default)
    {
        await Task.Yield();
        token.ThrowIfCancellationRequested();
        uint index = Native.if_nametoindex(bus);
        if (index == 0) throw new InvalidDataException("CAN 接口不存在");
        const int afCan = 29, sockRawCloexec = 3 | 0x80000, canRaw = 1;
        var file = new Native.PollFd { Fd = Native.socket(afCan, sockRawCloexec, canRaw), Events = 1 };
        if (file.Fd < 0) throw Native.Error("无法打开 SocketCAN");
        try
        {
            var address = new Native.Address { Family = afCan, Index = index };
            if (Native.bind(file.Fd, ref address, 24) != 0) throw Native.Error("无法绑定 CAN 接口");
            var buffer = new byte[16];
            long deadline = Environment.TickCount64 + c.Input!.ReplyMs;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (Environment.TickCount64 >= deadline) throw new TimeoutException("等待 CAN 帧超时");
                int status = Native.poll(ref file, 1, 50);
                if (status == 0 || status < 0 && Marshal.GetLastPInvokeError() == 4) continue;
                if (status < 0 || (file.Returned & 1) == 0) throw Native.Error("CAN 接口不可读");
                if (Native.recv(file.Fd, buffer, 16, 0x40) != 16 || buffer[4] > 8)
                    throw Native.Error("CAN 帧接收失败");
                uint key = BitConverter.ToUInt32(buffer);
                if ((key & 0x60000000u) != 0 || !_fields.ContainsKey(key)) continue;
                if (Native.ioctl(file.Fd, 0x8907, out var time) != 0) throw Native.Error("不能读取内核接收时刻");
                double ms = time.Seconds * 1000d + time.Nanoseconds * .000001;
                if (Accept(ms, key, buffer.AsSpan(8, buffer[4])) is { } sample)
                {
                    deadline = Environment.TickCount64 + c.Input.ReplyMs;
                    yield return sample;
                }
            }
        }
        finally { Native.close(file.Fd); }
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        internal struct Address { [FieldOffset(0)] internal ushort Family; [FieldOffset(4)] internal uint Index; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct PollFd { internal int Fd; internal short Events, Returned; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct Stamp { internal long Seconds, Nanoseconds; }
        [DllImport("libc")] internal static extern uint if_nametoindex(string name);
        [DllImport("libc",SetLastError=true)] internal static extern int socket(int family, int type, int protocol);
        [DllImport("libc",SetLastError=true)] internal static extern int bind(int fd, ref Address address, uint length);
        [DllImport("libc",SetLastError=true)] internal static extern int poll(ref PollFd events, nuint count, int timeout);
        [DllImport("libc",SetLastError=true)] internal static extern nint recv(int fd, [Out] byte[] data, nuint size, int flags);
        [DllImport("libc",SetLastError=true)] internal static extern int ioctl(int fd, nuint request, out Stamp stamp);
        [DllImport("libc")] internal static extern int close(int fd);
        internal static IOException Error(string reason) => new(reason + " · " + Marshal.GetLastPInvokeError());
    }
}
