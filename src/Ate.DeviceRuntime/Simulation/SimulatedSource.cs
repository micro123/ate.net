using System.Globalization;
using System.Net;
using System.Text;
using SimpleSharp.Communication.Simulation;
using SimpleSharp.TestEngine.Communication;

namespace Ate.Simulation;

internal enum SourceFault { None, Disconnect, Late, Malformed, StuckOn, LostEnable, Hold, Identity }

/// <summary>Independent instrument state. Both transports parse the same SCPI lines.</summary>
internal sealed partial class SimulatedSource : IAsyncDisposable
{
    private readonly LoopbackServer? _server;
    private readonly string _end;
    private double _setting;
    private readonly string _model;
    internal double Output => Enabled ? _model == "SIM-DC" ? _setting - 0.01 : _setting : 0;
    internal Func<(double Voltage, double Current)>? Circuit { get; set; }
    internal CompositeInstrument? Composite { get; init; }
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
        var protocol = new ByteSimulator(SimulatedRequests.Terminated(),
            async (request, token) => new(await Handle(request, token), PrefixBytes: 1));
        if (tcp)
        {
            _server = protocol.Listen(port);
            try
            {
                Profile = CommunicationServiceProfile.Tcp("sim.tcp", IPAddress.Loopback,
                    _server.Port, timeoutMs: timeoutMs, terminator: terminator);
            }
            catch { _server.DisposeAsync().AsTask().GetAwaiter().GetResult(); throw; }
        }
        else Profile = CommunicationServiceProfile.VirtualUart("sim.uart", Id,
            () => protocol.CreateStream(), timeoutMs: timeoutMs, terminator: terminator, baudRate: baud);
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
            case var line when Composite != null:
                reply = await Composite.Respond(line, this, token);
                Enabled = Composite.Enabled;
                break;
            case var line when _model is not ("SIM-DC" or "SIM-LOAD" or "SIM-DMM"):
                reply = await StandardResponse(line, token);
                break;
            case "OUTP?" when _model == "SIM-DC":
            case "INP?" when _model == "SIM-LOAD": reply = Enabled ? "1" : "0"; break;
            case "VOLT?" when _model == "SIM-DC":
            case "CURR?" when _model == "SIM-LOAD": reply = _setting.ToString("R", CultureInfo.InvariantCulture); break;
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

    public ValueTask DisposeAsync() => _server?.DisposeAsync() ?? ValueTask.CompletedTask;
}
