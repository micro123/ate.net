using System.Globalization;
using System.Text.Json;
using SimpleSharp.Communication;
using SimpleSharp.Communication.Protocols;

namespace Ate.Instruments.Zus;

public enum ZusSource { Screen, Memory }
public sealed record ZusChannel(int Number, bool Enabled, string? Coupling, double? Scale = null, double? Offset = null);
public sealed record ZusStatus(string Model, string Firmware, string RunMode, string Trigger,
    double SampleRateHz, int Depth, double SecondsPerDivision, IReadOnlyList<ZusChannel> Channels)
{
    [System.Text.Json.Serialization.JsonIgnore] public string PhysicalId { get; init; } = "";
}
public sealed record ZusCapture(string Model, string RunMode, ZusChannel Channel, ZusSource Source, ZusWaveform Waveform)
{
    [System.Text.Json.Serialization.JsonIgnore] public string PhysicalId { get; init; } = "";
}
public sealed record ZusPair(ZusCapture First, ZusCapture Second)
{
    // The protocol has no unique trigger identifier. Equal time grids alone do not prove a common trigger.
    public bool StoppedGridAligned => First.RunMode == "STOP" && Second.RunMode == "STOP" &&
        First.Waveform.SampleRateHz == Second.Waveform.SampleRateHz &&
        First.Waveform.Samples.Length == Second.Waveform.Samples.Length &&
        First.Waveform.StartSeconds == Second.Waveform.StartSeconds &&
        First.Waveform.TriggerSeconds == Second.Waveform.TriggerSeconds;
}

/// <summary>A local, read-only SCPI endpoint. No connection is made until the caller requests a reading.</summary>
public sealed class ZusScope
{
    public string Host { get; }
    public int Port { get; }
    private readonly CommunicationPlan _plan;

    public ZusScope(string host, int port = 5025, int timeoutMs = 3000)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Length > 253 || host.Any(char.IsWhiteSpace) ||
            Uri.CheckHostName(host) == UriHostNameType.Unknown)
            throw new ArgumentException("请填写示波器 IP 地址或主机名。");
        if (port is < 1 or > 65535) throw new ArgumentException("端口范围为 1 到 65535。");
        if (timeoutMs is < 1 or > 60000) throw new ArgumentOutOfRangeException(nameof(timeoutMs));
        Host = host;
        Port = port;
        var registry = new CommunicationRegistry();
        registry.RegisterNetworkTransports();
        registry.RegisterTextProtocols();
        // Text and binary transactions must share the same receiver, including optional block terminators.
        var definition = new
        {
            formatVersion = 1,
            objects = new object[]
            {
                new { id = "wire", typeId = "tcp.client", options = new { host, port, connectTimeoutMs = timeoutMs } },
                new { id = "scope", typeId = "scpi.text", dependencies = new { transport = "wire" },
                    options = new { operationTimeoutMs = timeoutMs, maximumResponseBytes = 1024 } }
            },
            exports = new
            {
                text = new { objectId = "scope", capability = "textCommands" },
                binary = new { objectId = "scope", capability = "scpiBinaryQueries" }
            }
        };
        _plan = CommunicationCompiler.Compile(CommunicationDefinition.Parse(JsonSerializer.Serialize(definition)), registry);
    }

    public Task<ZusStatus> ProbeAsync(CancellationToken token = default) =>
        WithSessionAsync(session => session.StatusAsync(token), token);

    public async Task<ZusCapture> CaptureAsync(int channel, ZusSource source = ZusSource.Screen,
        CancellationToken token = default)
    {
        Validate(channel, source);
        return await WithSessionAsync(session => session.ReadAsync(channel, source, token), token).ConfigureAwait(false);
    }

    public Task<ZusCapture> ReadScreenAsync(int channel, Action dispatch, CancellationToken token)
    {
        Validate(channel, ZusSource.Screen);
        return WithSessionAsync(session => session.ReadAsync(channel, ZusSource.Screen, token, dispatch:dispatch), token);
    }

    public async Task<ZusPair> CapturePairAsync(int first, int second, ZusSource source = ZusSource.Screen,
        CancellationToken token = default)
    {
        Validate(first, source);
        Validate(second, source);
        if (first == second) throw new ArgumentException("两路需要选择不同的物理输入。");
        return await WithSessionAsync(async session =>
        {
            var a = await session.ReadAsync(first, source, token).ConfigureAwait(false);
            var b = await session.ReadAsync(second, source, token).ConfigureAwait(false);
            if (a.RunMode != b.RunMode || b.RunMode != await session.ModeAsync(token).ConfigureAwait(false))
                throw new InvalidDataException("读取两路波形期间运行状态改变，请重试。");
            return new ZusPair(a, b);
        }, token).ConfigureAwait(false);
    }

    private async Task<T> WithSessionAsync<T>(Func<Session, Task<T>> read, CancellationToken token)
    {
        var session = await ConnectAsync(token).ConfigureAwait(false);
        T result;
        try { result = await read(session).ConfigureAwait(false); }
        catch (Exception error)
        {
            await RetireAfterFailure(session, error, token).ConfigureAwait(false);
            throw;
        }
        await session.DisposeAsync().ConfigureAwait(false);
        return result;
    }

    // A failed transaction also faults the receiver. Keep the original timeout or framing diagnosis.
    private static async Task RetireAfterFailure(IAsyncDisposable session, Exception error, CancellationToken token)
    {
        try { await session.DisposeAsync().ConfigureAwait(false); }
        catch (AggregateException retirement)
        {
            // Stopping the receiver can cancel the transaction's wait before it observes
            // the parser exception. In that case the session still owns the exact fault.
            error.Data["SessionRetirement"] = retirement;
            if (!token.IsCancellationRequested && error is CommunicationException transaction &&
                error.GetBaseException() is not CommunicationException { Diagnostic.Code: CommunicationError.ResourceLimit } &&
                retirement.Flatten().InnerExceptions.FirstOrDefault(e => e.GetBaseException() is
                    CommunicationException { Diagnostic.Code: CommunicationError.ResourceLimit }) is { } parser)
            {
                var limit = new CommunicationException(CommunicationError.ResourceLimit, "示波器应答超出接收上限。",
                    parser, evidence: transaction.Evidence);
                limit.Data["Transaction"] = transaction;
                throw limit;
            }
        }
        if (token.IsCancellationRequested) throw new OperationCanceledException("已取消示波器查询。", error, token);
    }

    private static void Validate(int channel, ZusSource source)
    {
        if (channel is < 1 or > 4) throw new ArgumentOutOfRangeException(nameof(channel));
        if (!Enum.IsDefined(source)) throw new ArgumentOutOfRangeException(nameof(source));
    }

    internal async Task<Session> ConnectAsync(CancellationToken token)
    {
        var connection = await _plan.OpenConfiguredAsync(token).ConfigureAwait(false);
        try
        {
            var text = connection.Get<ITextCommands>("text");
            string id = await text.QueryAsync("*IDN?", token).ConfigureAwait(false);
            var fields = id.Split(',', 4, StringSplitOptions.TrimEntries);
            if (fields.Length != 4 || fields.Any(string.IsNullOrWhiteSpace) || id.Any(char.IsControl))
                throw new InvalidDataException("设备标识无效，请核对设备和 SCPI 回显。");
            string model = fields[1];
            bool compatible = model.Equals("ZUS8000-adapter", StringComparison.OrdinalIgnoreCase);
            if (!compatible && (model.Length is < 7 or > 64 ||
                !model.StartsWith("ZUS", StringComparison.OrdinalIgnoreCase) || model[3] is not ('5' or '6') ||
                model.AsSpan(4, 3).ContainsAnyExceptInRange('0', '9') || !model.Skip(7).All(char.IsAsciiLetter)))
                throw new InvalidDataException("未识别到支持的 ZUS 型号，请核对设备和 SCPI 回显。");
            // The compatible endpoint implements acquisition and channel queries, but may silently
            // ignore a run-state or echo query. Never issue such a query and reuse a timed-out socket.
            if (!compatible && (await text.QueryAsync(":SCPI:ECHO?", token).ConfigureAwait(false)).Trim() != "0")
                throw new InvalidDataException("请在仪器上关闭 SCPI 回显后重试。");
            return new(connection, text, model, fields[2], fields[3], compatible);
        }
        catch (Exception error)
        {
            await RetireAfterFailure(connection, error, token).ConfigureAwait(false);
            throw;
        }
    }

    internal sealed class Session(CommunicationSession connection, ITextCommands text, string model,
        string serial, string firmware, bool compatible) : IAsyncDisposable
    {
        internal string Model => model;
        internal string PhysicalId => model + ":" + serial;
        internal bool SupportsRunState => !compatible;
        public ValueTask DisposeAsync() => connection.DisposeAsync();

        internal async Task<string> ModeAsync(CancellationToken token, Action? dispatch = null)
        {
            if (compatible) return "未知";
            dispatch?.Invoke();
            string mode = (await text.QueryAsync(":RUNmode?", token).ConfigureAwait(false)).Trim().ToUpperInvariant();
            return mode is "STOP" or "RUN" or "SINGLE" ? mode : throw new InvalidDataException("示波器运行状态无效。");
        }

        private async Task<ZusChannel> ChannelAsync(int channel, CancellationToken token, Action? dispatch = null)
        {
            dispatch?.Invoke();
            string display = await text.QueryAsync($":CHANnel{channel}:DISPlay?", token).ConfigureAwait(false);
            if (display.Trim() == "0") return new(channel, false, null);
            if (display.Trim() != "1") throw new InvalidDataException($"CH{channel} 开关状态无效。");
            dispatch?.Invoke();
            string value = await text.QueryAsync($":CHANnel{channel}:COUPling?", token).ConfigureAwait(false);
            string coupling = value.Trim().ToUpperInvariant();
            if (coupling is not ("AC" or "DC" or "GND")) throw new InvalidDataException($"CH{channel} 耦合状态无效。");
            return new(channel, true, coupling);
        }

        private async Task<double> NumberAsync(string query, CancellationToken token, bool positive = true)
        {
            string value = await text.QueryAsync(query, token).ConfigureAwait(false);
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ||
                !double.IsFinite(number) || positive && number <= 0)
                throw new InvalidDataException($"{query} 数值应答无效。");
            return number;
        }

        internal async Task<ZusStatus> StatusAsync(CancellationToken token)
        {
            string mode = await ModeAsync(token).ConfigureAwait(false);
            string trigger = compatible ? "未知" : (await text.QueryAsync(":TRIGger:STATE?", token).ConfigureAwait(false)).Trim();
            double hz = await NumberAsync(":ACQuire:SRATe?", token).ConfigureAwait(false);
            double depth = await NumberAsync(":ACQuire:DEPTh?", token).ConfigureAwait(false);
            if (depth > int.MaxValue || depth != Math.Truncate(depth)) throw new InvalidDataException("存储深度无效。");
            double scale = await NumberAsync(":TIMebase:SCALe?", token).ConfigureAwait(false);
            var channels = new ZusChannel[4];
            for (int i = 0; i < channels.Length; i++)
            {
                var ch = await ChannelAsync(i + 1, token).ConfigureAwait(false);
                channels[i] = !ch.Enabled ? ch : ch with
                {
                    Scale = await NumberAsync($":CHANnel{ch.Number}:SCALe?", token).ConfigureAwait(false),
                    Offset = await NumberAsync($":CHANnel{ch.Number}:OFFSet?", token, false).ConfigureAwait(false)
                };
            }
            return new(model, firmware, mode, trigger, hz, (int)depth, scale, channels) { PhysicalId = PhysicalId };
        }

        internal async Task<ZusCapture> ReadAsync(int channel, ZusSource source, CancellationToken token,
            string? liveCoupling = null, Action? dispatch = null)
        {
            Validate(channel, source);
            var info = await ChannelAsync(channel, token, dispatch).ConfigureAwait(false);
            if (!info.Enabled) throw new InvalidDataException($"CH{channel} 未开启，请在示波器面板上启用。");
            if (liveCoupling != null && info.Coupling != liveCoupling)
                throw new InvalidDataException($"CH{channel} 实际耦合为 {info.Coupling}，与测试要求的 {liveCoupling} 不符。");
            string mode = await ModeAsync(token, dispatch).ConfigureAwait(false);
            if (source == ZusSource.Memory && mode == "未知")
                throw new InvalidDataException("兼容模式无法确认停止状态，请改用屏幕波形。");
            if (source == ZusSource.Memory && mode != "STOP")
                throw new InvalidDataException("读取内存需要先在示波器面板停止采集，或改用屏幕波形。");
            if (liveCoupling != null && mode != "RUN")
                throw new InvalidDataException("测试采集要求示波器处于 RUN，不能把存储的波形作为新测量。");
            bool memory = source == ZusSource.Memory;
            var options = new ScpiBinaryBlockOptions(ZusWaveform.MaximumBytes, memory ? 60000 : 12000,
                ScpiBinaryTerminator.OptionalLfOrCrLf, AllowExtendedLength: true, ZeroMeansNoData: true);
            dispatch?.Invoke();
            var binary = connection.Get<IScpiBinaryQueries>("binary");
            var result = await binary.QueryBlockAsync($":WAVE:READ? CHANnel{channel},{(memory ? "MEMORY" : "SCREEN")}",
                options, token).ConfigureAwait(false);
            if (result.Payload == null) throw new InvalidDataException($"CH{channel} 尚无波形记录（#0）。");
            if ((memory || liveCoupling != null) && await ModeAsync(token, dispatch).ConfigureAwait(false) != mode)
                throw new InvalidDataException("读取期间采集状态已改变，请重新采集。");
            return new(model, mode, info, source, new ZusWaveform(result.Payload, token)) { PhysicalId = PhysicalId };
        }
    }
}
