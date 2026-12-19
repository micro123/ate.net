using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using SimpleSharp.Communication;
using SimpleSharp.TestEngine.Communication;

namespace Ate.Simulation;

internal enum SourceFault { None, Disconnect, Late, Malformed, StuckOn, LostEnable, Hold, Identity }

/// <summary>Independent instrument state. Both transports parse the same SCPI lines.</summary>
internal sealed partial class SimulatedSource : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly TcpListener? _listener;
    private readonly Task? _server;
    private readonly string _end;
    private double _setting;
    private readonly string _model;
    internal double Output => Enabled ? _model == "SIM-DC" ? _setting - 0.01 : _setting : 0;
    internal Func<(double Voltage, double Current)>? Circuit { get; set; }
    internal readonly string Id = Guid.NewGuid().ToString("N");
    internal volatile bool Enabled;
    internal int EnableCount;
    internal SourceFault Fault;
    internal DriverMonitor? Monitor;
    internal readonly TaskCompletionSource Measuring = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal readonly TaskCompletionSource Continue = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal CommunicationServiceProfile Profile { get; }

    internal SimulatedSource(bool tcp, int timeoutMs = 2000, int baud = 115200, string terminator = "lf", int port = 0,
        string model = "SIM-DC")
    {
        _model = model;
        _end = terminator == "lf" ? "\n" : "\r\n";
        if (tcp)
        {
            _listener = new(IPAddress.Loopback, port);
            _listener.Start();
            try
            {
                Profile = CommunicationServiceProfile.Tcp("sim.tcp", IPAddress.Loopback,
                    ((IPEndPoint)_listener.LocalEndpoint).Port, timeoutMs: timeoutMs, terminator: terminator);
                _server = Serve(_listener, _stop.Token);
            }
            catch { _listener.Stop(); throw; }
        }
        else Profile = CommunicationServiceProfile.VirtualUart("sim.uart", Id,
            () => new VirtualWire(Handle), timeoutMs: timeoutMs, terminator: terminator, baudRate: baud);
    }

    private async Task Serve(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync(token);
                client.NoDelay = true;
                var stream = client.GetStream();
                var frame = new byte[4098];
                int used = 0;
                while (await stream.ReadAsync(frame.AsMemory(used, 1), token) != 0)
                {
                    used++;
                    if (frame[used - 1] != '\n')
                    {
                        if (used == frame.Length) throw new IOException("Command too long");
                        continue;
                    }
                    var data = await Handle(frame[..used], token);
                    used = 0;
                    if (data.Length == 0) continue;
                    await stream.WriteAsync(data.AsMemory(0, 1), token);
                    await Task.Yield();
                    await stream.WriteAsync(data.AsMemory(1), token);
                }
            }
            catch (IOException) { }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (SocketException) when (token.IsCancellationRequested) { return; }
        }
    }

    private async Task<byte[]> Handle(byte[] data, CancellationToken token)
    {
        if (Monitor is not { } monitor || data.AsSpan().StartsWith("*IDN?"u8)) return await Respond(data, token);
        return await monitor.Exchange(data, () => Respond(data, token));
    }

    private async Task<byte[]> Respond(byte[] data, CancellationToken token)
    {
        var text = Encoding.ASCII.GetString(data);
        if (!text.EndsWith(_end, StringComparison.Ordinal)) throw new IOException("Incomplete frame");
        var command = text[..^_end.Length];
        string? reply = null;
        switch (command)
        {
            case "*IDN?": reply = $"ATE,{_model}," + (Fault == SourceFault.Identity ? "unknown" : Id) + ",1"; break;
            case "*OPC?": reply = "1"; break;
            case var line when _model is not ("SIM-DC" or "SIM-LOAD" or "SIM-DMM"):
                reply = await StandardResponse(line, token);
                break;
            case "OUTP?" when _model == "SIM-DC":
            case "INP?" when _model == "SIM-LOAD": reply = Enabled ? "1" : "0"; break;
            case "OUTP ON" when _model == "SIM-DC":
            case "INP ON" when _model == "SIM-LOAD":
                Enabled = true;
                Interlocked.Increment(ref EnableCount);
                if (Fault == SourceFault.LostEnable) throw new IOException("Disconnected after output enabled");
                break;
            case "OUTP OFF" when _model == "SIM-DC":
            case "INP OFF" when _model == "SIM-LOAD": if (Fault != SourceFault.StuckOn) Enabled = false; break;
            case "MEAS:VOLT?" when _model != "SIM-LOAD":
            case "MEAS:CURR?" when _model != "SIM-DC":
                Measuring.TrySetResult();
                if (Fault == SourceFault.Disconnect) throw new IOException("Disconnected");
                if (Fault == SourceFault.Late) await Task.Delay(500, token);
                if (Fault == SourceFault.Hold) await Continue.Task.WaitAsync(token);
                double measured = Output;
                if (_model == "SIM-DMM")
                {
                    var circuit = Circuit?.Invoke() ?? throw new IOException("Meter is not connected");
                    measured = command == "MEAS:VOLT?" ? circuit.Voltage : circuit.Current;
                }
                reply = Fault == SourceFault.Malformed ? "NaN" : measured.ToString("R", CultureInfo.InvariantCulture);
                break;
            default:
                if (_model == "SIM-DMM" || !command.StartsWith(_model == "SIM-LOAD" ? "CURR " : "VOLT ", StringComparison.Ordinal) ||
                    !double.TryParse(command.AsSpan(5), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
                    !double.IsFinite(value) || value < 0 || value > (_model == "SIM-LOAD" ? 5 : 30))
                    throw new IOException("Unknown command or invalid setpoint");
                _setting = value;
                break;
        }
        return reply == null ? [] : Encoding.ASCII.GetBytes(reply + _end);
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        try { if (_server != null) await _server; }
        finally { _listener?.Stop(); _stop.Dispose(); }
    }
}

/// <summary>In-memory UART for bounded request/reply fixtures. Fragment reads into at most two bytes.</summary>
internal sealed class VirtualWire(Func<byte[], CancellationToken, Task<byte[]>> respond) : ICommunicationObject, IByteStream
{
    private readonly Channel<byte> _input = Channel.CreateBounded<byte>(8192);
    public ByteStreamStatus Status => new(true, true, null, null);
    public object GetCapability(string id) => this;
    public ValueTask OpenAsync(CommunicationObjectContext context, CancellationToken token) => ValueTask.CompletedTask;
    public void RequestStop() => _input.Writer.TryComplete();
    public ValueTask CloseAsync() { RequestStop(); return ValueTask.CompletedTask; }
    public void DisposeCreated() => RequestStop();
    public async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var response = await respond(buffer.ToArray(), cancellationToken);
        foreach (byte value in response) await _input.Writer.WriteAsync(value, cancellationToken);
    }
    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.IsEmpty || !await _input.Reader.WaitToReadAsync(cancellationToken)) return 0;
        int count = 0;
        while (count < Math.Min(2, buffer.Length) && _input.Reader.TryRead(out byte value)) buffer.Span[count++] = value;
        return count;
    }
}
