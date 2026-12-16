using System.Buffers.Text;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using SimpleSharp.Communication;
using SimpleSharp.Communication.Serial;

namespace Ate.Visual;

internal static partial class PcsDevice
{
    internal static async Task<PcsCapture> Acquire(PcsPlan plan, PcsCase c, string endpoint, int port,
        CancellationToken token, Action<PcsProgress>? progress = null)
    {
        var input = c.Input ?? throw new InvalidDataException("请先应用点表");
        if (c.Capture != null) throw new InvalidDataException("当前工况已有记录");
        c.Validate(plan);
        token.ThrowIfCancellationRequested();
        if (!PcsSession.Valid(endpoint) || string.IsNullOrWhiteSpace(endpoint))
            throw new InvalidDataException("请填写本次连接使用的端点");
        if (input.Protocol == PcsProtocol.SocketCan) return await PcsCan.Acquire(plan, c, endpoint, token, progress);
        var registry = new CommunicationRegistry();
        string typeId, source = "设备记录";
        object options;
        if (input.Protocol == PcsProtocol.ModbusRtu)
        {
            if (OperatingSystem.IsLinux() && endpoint.StartsWith("/dev/pts/", StringComparison.Ordinal)) source = "回环";
            registry.RegisterSerialTransport();
            typeId = "serial.port";
            options = new
            {
                portName = endpoint, baudRate = input.Baud, openTimeoutMs = input.ReplyMs,
                parity = input.SerialMode[1] switch { 'E' => "even", 'O' => "odd", _ => "none" },
                stopBits = input.SerialMode[2] == '2' ? "two" : "one"
            };
        }
        else
        {
            if (!IPAddress.TryParse(endpoint, out var ip) || port is < 1 or > 65535)
                throw new InvalidDataException("请填写设备 IP 地址和端口");
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
                throw new InvalidDataException("不能使用未指定地址");
            if (IPAddress.IsLoopback(ip)) source = "回环";
            registry.RegisterNetworkTransports();
            typeId = "tcp.client";
            options = new { host = ip.ToString(), port, connectTimeoutMs = input.ReplyMs, noDelay = true };
        }
        var config = CommunicationDefinition.Parse(JsonSerializer.Serialize(new
        {
            formatVersion = 1, objects = new[] { new { id = "meter", typeId, options } },
            exports = new { samples = new { objectId = "meter", capability = "byteStream" } }
        }));
        var connection = CommunicationCompiler.Compile(config, registry);
        await using var session = await connection.OpenConfiguredAsync(token);
        var link = session.Get<IByteStream>("samples");
        var stream = input.Poll ? new PcsModbus(input).Poll(link, c.PeriodMs) : TimedStream(link, input);
        return await PcsRecorder.Record(plan, c, source, stream, token, progress);
    }

    // ASCII frames from an instrument or a gateway. The first field is the sample time in ms.
    internal static async IAsyncEnumerable<PcsFrame> TimedStream(IByteStream link, PcsInput input,
        [EnumeratorCancellation] CancellationToken token = default)
    {
        byte[] buffer = new byte[16384], line = new byte[8192];
        int used = 0;
        double[] fields = new double[129], raw = new double[input.Points.Length];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            timeout.CancelAfter(input.ReplyMs);
            int n;
            try { n = await link.ReadAsync(buffer, timeout.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException("等待采集数据超时");
            }
            timeout.CancelAfter(Timeout.Infinite);
            if (n == 0)
            {
                if (used != 0) throw new InvalidDataException("采集数据行未结束");
                yield break;
            }
            for (int i = 0; i < n; i++)
            {
                if (buffer[i] != '\n')
                {
                    if (used >= line.Length) throw new InvalidDataException("采集数据行过长");
                    line[used++] = buffer[i];
                    continue;
                }
                int length = used > 0 && line[used-1] == '\r' ? used-1 : used;
                int count = Parse(line.AsSpan(0, length), fields);
                used = 0;
                for (int j = 0; j < raw.Length; j++)
                {
                    int k = input.Points[j].Address + 1;
                    if (k >= count) throw new InvalidDataException($"缺少第 {k} 列采集数据");
                    raw[j] = fields[k];
                }
                yield return new(fields[0], raw);
            }
        }
    }

    private static int Parse(ReadOnlySpan<byte> line, double[] fields)
    {
        int index = 0;
        while (true)
        {
            int comma = line.IndexOf((byte)',');
            var field = comma < 0 ? line : line[..comma];
            if (index == fields.Length || !Utf8Parser.TryParse(field, out double value, out int length) ||
                length != field.Length || !double.IsFinite(value))
                throw new InvalidDataException("采集流应为毫秒时间戳和逗号分隔的有限数值");
            fields[index++] = value;
            if (comma < 0) return index;
            line = line[(comma + 1)..];
        }
    }
}
