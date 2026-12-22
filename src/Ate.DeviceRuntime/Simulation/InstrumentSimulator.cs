using System.Globalization;
using System.Text;
using Ate.Instruments;
using Ate.Devices;

namespace Ate.Simulation;

internal sealed partial class SimulatedSource
{
    private int _address;
    private double _frequency = 50;
    internal int Address => Enabled ? _address : 0;
    private static string Decimal(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private async Task<string?> StandardResponse(string command, CancellationToken token)
    {
        if (command.Contains('?') && command is not ("OUTP?" or "CTRL?"))
        {
            Measuring.TrySetResult();
            if (Fault == SourceFault.Disconnect) throw new IOException("模拟设备已断开。");
            if (Fault == SourceFault.Late) await Task.Delay(500, token);
            if (Fault == SourceFault.Malformed) return "bad-frame";
        }
        void Enable()
        {
            Enabled = true;
            Interlocked.Increment(ref EnableCount);
            if (Fault == SourceFault.LostEnable) throw new IOException("模拟写入确认丢失。");
        }
        void Setting(double limit)
        {
            if (!double.TryParse(command.AsSpan(5), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
                !double.IsFinite(value) || value < 0 || value > limit)
                throw new IOException("模拟设定值越界。");
            _setting = value;
        }
        string state = Enabled ? "1" : "0";
        switch (_model, command)
        {
            case ("SIM-AC-SOURCE", var volts) when volts.StartsWith("VOLT ", StringComparison.Ordinal):
                Setting(250); return null;
            case ("SIM-AC-SOURCE", var frequency) when frequency.StartsWith("FREQ ", StringComparison.Ordinal):
                if (!double.TryParse(frequency.AsSpan(5),NumberStyles.Float,CultureInfo.InvariantCulture,out var hz) ||
                    !double.IsFinite(hz) || hz is <1 or >1000) throw new IOException("模拟交流频率越界。");
                _frequency=hz; return null;
            case ("SIM-AC-SOURCE","READ:AC?"): return Decimal(Output)+","+Decimal(_frequency)+","+state;
            case ("SIM-AC-SOURCE","OUTP?"): return state;
            case ("SIM-AC-SOURCE","OUTP ON"): Enable(); return null;
            case ("SIM-AC-SOURCE","OUTP OFF"): if (Fault != SourceFault.StuckOn) Enabled=false; return null;
            case ("SIM-CURRENT", var line) when line.StartsWith("CURR ", StringComparison.Ordinal):
                Setting(2); return null;
            case ("SIM-CONTROLLER", var line) when line.StartsWith("TEMP ", StringComparison.Ordinal):
                Setting(80); return null;
            case ("SIM-CURRENT", "OUTP ON"):
            case ("SIM-CONTROLLER", "CTRL ON"):
            case ("SIM-RELAY", "RELAY ON"):
                Enable(); return null;
            case ("SIM-CURRENT", "OUTP OFF"):
            case ("SIM-CONTROLLER", "CTRL OFF"):
            case ("SIM-RELAY", "RELAY OFF"):
            case ("SIM-MATRIX", "ROUT:OPEN:ALL"):
                if (Fault != SourceFault.StuckOn) Enabled = false;
                return null;
            case ("SIM-CURRENT", "OUTP?"):
            case ("SIM-CONTROLLER", "CTRL?"):
            case ("SIM-RELAY", "RELAY?"): return state;
            case ("SIM-CURRENT", "READ:CURR?"): return Decimal(Output) + "," + state;
            case ("SIM-CONTROLLER", "READ:TEMP?"): return Decimal(Enabled ? _setting : 23.5) + "," + state;
            case ("SIM-MATRIX", "ROUT:ADDR?"): return Decimal(Address);
            case ("SIM-MATRIX", var line) when line.StartsWith("ROUT:CLOS ", StringComparison.Ordinal):
                var parts = line[10..].Split(',');
                if (parts.Length != 2 || !int.TryParse(parts[0], out var row) || row is < 1 or > 4 ||
                    !int.TryParse(parts[1], out var column) || column is < 1 or > 8) throw new IOException("矩阵通道错误。");
                _address = row * 100 + column;
                Enable();
                return null;
        }
        var (voltage, current) = Circuit?.Invoke() ?? throw new IOException("未接入测量电路。");
        return (_model, command) switch
        {
            ("SIM-VOLTMETER", "MEAS:VOLT?") => Decimal(voltage),
            ("SIM-AMMETER", "MEAS:CURR?") => Decimal(current),
            ("SIM-ANALYZER", "MEAS:POW?") => string.Join(',', Decimal(voltage), Decimal(current), Decimal(voltage * current)),
            ("SIM-SCOPE", var line) when line.StartsWith("WAV:DATA? ", StringComparison.Ordinal) => Wave(line[10..], voltage),
            _ => throw new IOException("模拟仪器不支持该指令。")
        };
    }

    internal DeviceExcitation? Excitation { get; set; }
    private string Wave(string header, double voltage)
    {
        var parts = header.Split(',');
        if (parts.Length != 4 || parts[0] is not ("CH1" or "CH2") || !int.TryParse(parts[1], out var count) ||
            count is < 8 or > Oscilloscope.MaximumSamples || !int.TryParse(parts[2], out var interval) ||
            interval is < 10 or > 1000 || parts[3] is not ("AC" or "DC"))
            throw new IOException("无效采样设置。");
        // CH2 observes a 2:1 divider. 100 Hz ripple, 20 mV peak at the input.
        double gain = parts[0] == "CH1" ? 1 : .5;
        double dc = parts[3] == "AC" ? 0 : voltage;
        var line = new StringBuilder(header);
        for (int i = 0; i < count; i++)
        {
            double ripple = Excitation is { } signal
                ? signal.Sample(i * interval, parts[3] == "AC")
                : voltage <= 0 ? 0 : .02 * Math.Sin(Math.Tau * 100 * i * interval / 1_000_000);
            line.Append(',').Append(((dc + ripple) * gain).ToString("F6", CultureInfo.InvariantCulture));
        }
        return line.ToString();
    }
}
