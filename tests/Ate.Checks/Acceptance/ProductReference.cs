using Ate;
using Ate.Scripts;
using SimpleSharp.TestEngine;
using static VirtualProduct;

// Independent reference data and calculations. No product JS, calibration file or lab values are
// evaluated here. Compare every completed measurement and every raw sample, even before a fault.
internal sealed class ProductReference
{
    private readonly Dictionary<string, double> _maxima = [];
    internal IReadOnlyDictionary<string, double> Maxima => _maxima;
    internal long Measurements { get; private set; }
    internal long Samples { get; private set; }
    internal int Reports { get; private set; }
    internal int ReviewOnly { get; private set; }
    private ArchivedRun _record = null!;
    private MeasurementResult[] _rows = [];
    private string _serial = "";
    private int _i, _wave, _revision, _station;
    private bool _out, _err;

    private void Compare(string name, double actual, double expected, double tolerance)
    {
        double delta = Math.Abs(actual - expected);
        if (!(delta <= tolerance)) throw new InvalidDataException(
            $"{_serial} #{_i} {name}, got {actual:R}, expected {expected:R}, tolerance {tolerance}");
        _maxima[name] = Math.Max(_maxima.GetValueOrDefault(name), delta);
    }

    private void Measure(string label, string unit, double low, double high, double expected,
        double? raw = null, double? ticks = null)
    {
        Ensure(_i < _rows.Length, $"{_serial} missing {label}");
        var row = _rows[_i];
        var values = _record.Run.Steps[_i++].Outputs;
        bool pass = expected >= low && expected <= high;
        Ensure(row.Id == label && row.Unit == unit && row.Low == low && row.High == high &&
            row.Verdict == (pass ? TestVerdict.Pass : TestVerdict.Fail), $"{_serial} #{_i} {label} {low}..{high} {unit} vs {row}");
        Ensure(values["resource"].Text!.EndsWith("-" + _record.Run.StationId, StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(values["channel"].Text) && values["waitMs"].Number >= 0, "virtual resource");
        double tolerance = unit switch
        {
            "count" => 0, "dB" or "deg" or "Hz" => .01, "%" or "°C" => .001,
            "ms" or "us" => ticks!.Value, _ => 1e-6
        };
        Compare("raw", values["raw"].Number, raw ?? expected, 1e-6);
        Compare(unit, row.Value, expected, tolerance);
        Measurements++;
    }

    private Trace SamplesOf(string clock, string channel, string unit, int count, double sampleRate, Func<int,double> reference)
    {
        Ensure(_wave < _record.Traces.Length, _serial + " missing trace");
        var trace = _record.Traces[_wave++];
        Ensure(trace.Label == _rows[_i-1].Id && trace.Run == _record.Run.StationRunId &&
            trace.Channel == channel && trace.Unit == unit && trace.Clock == clock && trace.FirstSample == 0 &&
            trace.Samples.Length == count && Math.Abs(trace.Period * sampleRate - 1) < 1e-12, _serial + " trace metadata " + trace.Label);
        double max = 0;
        for (int n = 0; n < count; ++n) max = Math.Max(max, Math.Abs(reference(n)-trace.Samples[n]));
        Compare("sample", max, 0, unit == "count" ? 0 : 1e-6);
        Samples += count;
        return trace;
    }

    private SignalReading Spectrum(Trace trace, int frequency, double peak, double phase)
    {
        var reading = SignalReading.Analyze(trace);
        Compare("Hz", reading.Frequency!.Value, frequency, .01);
        Compare("Vrms", reading.Amplitude!.Value, peak / Math.Sqrt(2), 1e-5);
        Compare("Vpeak", reading.Amplitude.Value * Math.Sqrt(2), peak, 1e-5);
        Compare("deg", reading.Phase!.Value, phase, .01);
        return reading;
    }

    internal void Verify(VirtualProduct p, int version, ArchivedRun record, bool debug = false)
    {
        _record = record;
        var result = record.Run;
        _serial = result.DutId;
        _revision = version == 2 ? 1 : 0;
        _station = result.StationId[0] - 'A';
        _out = _serial.Contains("-OUT-");
        _err = _serial.Contains("-ERR-");
        bool cancel = _serial.Contains("-WAIT-");
        bool incomplete = cancel || _err;
        _rows = ScriptBench.Measurements(result);
        _i = _wave = 0;
        var state = cancel ? TestRunState.Cancelled : _err ? TestRunState.Error : TestRunState.Completed;
        var verdict = _out ? TestVerdict.Fail : TestVerdict.Pass;
        var expectedCount = cancel ? 0 : _err ? p.CompletedBeforeError : p.Measures;
        if (result.State != state || (incomplete ? result.Verdict == TestVerdict.Pass : result.Verdict != verdict) ||
            _rows.Length != expectedCount || !result.Simulation ||
            result.Purpose != (debug ? TestRunPurpose.LiveDebug : TestRunPurpose.Simulation))
            throw new InvalidDataException(_serial + " unexpected outcome, " + string.Join("\n", ScriptBench.Describe(result)));
        Ensure(record.ReportVerified && !record.Evidence.Contains("损坏") && (incomplete || record.IntegrityVerified),
            _serial + $" history {record.Evidence}, report={record.ReportVerified}, state={result.State}, " +
            $"traces={record.Traces.Length}, errors={string.Join(" | ", result.Errors)}");
        Reports++;
        if (!record.IntegrityVerified) ReviewOnly++;
        if (cancel) { Ensure(record.Traces.Length == 0, "cancel retained stale traces"); return; }
        if (_err) Ensure(ScriptBench.Describe(result).Any(s => s.Contains(p.Fault)), _serial + " wrong diagnostic");
        switch (p.Name)
        {
            case "Converter": Power(); break;
            case "Temperature": Temperature(); break;
            case "DigitalIO": Logic(); break;
            case "Amplifier": Amplifier(); break;
            default: throw new InvalidDataException(p.Name);
        }
        Ensure(_i == _rows.Length && _wave == record.Traces.Length, _serial + " unexpected measurements");
    }

    private void Power()
    {
        Measure("上电", "V", 9, 9, 9);
        double dc = 4.988 + .002 * _station + .01 * _revision;
        double tau = (_out ? 3.8 : 1.4) + .03 * _station;
        double rise = Math.Ceiling(20 * Math.Log(10) * tau) / 20;
        Measure("启动时间", "ms", 2.5, 4.5, rise, dc, .05);
        var start = SamplesOf("START", "SCOPE", "V", 256, 20_000,
            n => dc - dc * Math.Pow(Math.Exp(-1 / (20*tau)), n));
        Compare("rise-ms", Array.FindIndex(start.Samples, v => v >= dc * .9) / 20d, rise, .05);
        foreach (int vin in new[] { 9, 12, 15 })
        {
            Measure($"输入 {vin}V", "V", vin, vin, vin);
            double unloaded = dc + (vin - 9) * .004;
            double r = _out ? .15 : .03;
            // Tabulated dissipation (W) at 9 V for each of the three loads.
            foreach (var (amps, baseLoss) in new[] { (.25, .1103125), (1, .205), (2, .480) })
            {
                string at = FormattableString.Invariant($"{vin}V / {amps}A");
                Measure("加载 " + at, "A", amps, amps, amps);
                if (_err) return;
                double v = unloaded - r * amps;
                Measure("输出 " + at, "V", 4.88, 5.08, v);
                double loss = baseLoss + (vin - 9) * .004 + (_out ? .8 : 0);
                Measure("效率 " + at, "%", 89, 100, 100 / (1 + loss / (amps * v)), (loss + amps * v) / vin);
            }
            double peak = (.016 + (vin - 9) / 3000d) + (_out ? .03 : 0);
            double level = unloaded - 2 * r;
            Measure($"满载纹波 {vin}V", "mV", 0, 45, peak * 2000, level);
            var ripple = SamplesOf("RIPPLE", "SCOPE", "V", 128, 320_000, n => level + peak * Math.Cos(Math.PI * (n % 16) / 8));
            Spectrum(ripple, 20_000, peak, 0);
        }
        Measure("卸载", "A", 0, 0, 0);
    }

    private void Temperature()
    {
        Measure("通信 CRC", "count", 37, 37, 37);
        foreach (int t in new[] { 0, 100, 50, 25 })
        {
            Measure($"温槽 {t}°C", "°C", t, t, t);
            for (int ch = 0; ch < 4; ++ch)
            {
                if (_err && t == 50 && ch == 2) return;
                int bias = new[] { 1900, 2000, 1980, 2020 }[ch] + _station + 3 * _revision;
                int slope = new[] { 100, 120, 110, 100 }[ch];
                string suffix = " CH" + (ch + 1);
                if (t == 0) Measure("零点码" + suffix, "count", 1800, 2200, bias);
                else if (t == 100) Measure("满量程跨度" + suffix, "count", 9000, 13000, 100 * slope, 100 * slope + bias);
                else
                {
                    double offset = _out && ch == 1 ? 85 : 4 * (ch - 1) + _station;
                    double error = Math.Floor(.5 + offset * slope * (t == 50 ? 1 : .75) / 100);
                    double code = bias + t * slope + error;
                    if (t == 50) Measure("中点线性偏差" + suffix, "°C", -.15, .15, error/slope, code);
                    else Measure("校准后温度" + suffix, "°C", 24.85, 25.15, t + error/slope, code);
                }
            }
        }
        for (int i = 0; i < 4; ++i)
        {
            int ms = _out && i == 3 ? 82 : new[] { 22, 26, 31, 36 }[i] + _station;
            double expected = ((ms + 1) / 2) * 2;
            Measure("响应时间", "ms", 15, 45, expected, 70, 2);
            var trace = SamplesOf("THERMAL", "PROBE", "°C", 128, 500, n => 70 - 50 * Math.Pow(Math.Exp(-2d/ms), n));
            Compare("response-ms", 2 * Array.FindIndex(trace.Samples, t => t >= 51.6060279414), expected, 2);
        }
    }

    private void Logic()
    {
        // Pin readings by pattern, including all walking ones and checkerboards.
        int[] patterns = [0, 1, 2, 4, 8, 16, 32, 64, 128, 85, 170, 255];
        int[] pins = [0, 8, 1, 32, 2, 128, 16, 4, 64, 172, 83, 255];
        for (int i = 0; i < patterns.Length; ++i)
        {
            int word = patterns[i];
            string text = Convert.ToString(word, 2).PadLeft(8, '0');
            Measure("输出 " + text, "count", word, word, word);
            if (_err && word == 4) return;
            int actual = _out && word is 8 or 32 ? 40 - word : word;
            Measure("回环 " + text, "count", word, word, actual, pins[Array.IndexOf(patterns, actual)]);
        }
        Measure("输出清零", "count", 0, 0, 0);
        for (int line = 0; line < 8; ++line)
        {
            double expected = 7.5 + .5 * (line + _station + _revision) + (_out && line == 6 ? 14 : 0);
            Measure("传播延时 D" + line, "us", 5, 15, expected, 4, .5);
            var wave = SamplesOf("EDGE", "EDGE", "count", 96, 2e6, n => n / 2d - 2 >= expected ? 1 : 0);
            Compare("edge-us", Array.IndexOf(wave.Samples, 1d) / 2d - 2, expected, .5);
        }
        foreach (bool make in new[] { true, false })
        {
            int tick = (make ? (_out ? 56 : 24) : 15) + _station;
            double v = make ? 1 : 0;
            Measure(make ? "吸合时间" : "释放时间", "ms", make ? 4 : 3, make ? 10 : 7, tick/4d, v, .25);
            var wave = SamplesOf("CONTACT", "CONTACT", "count", 96, 4000, n => n < tick && n != tick - 2 ? 1-v : v);
            Compare("contact-ms", (1 + Array.LastIndexOf(wave.Samples, 1-v)) / 4d, tick/4d, .25);
        }
    }

    private void Amplifier()
    {
        double ratio = _out ? .72 : .987;
        double noise = _out ? .012 : .001;
        double thd = _out ? 4 : .5;
        double snr = -20 * Math.Log10(noise);
        foreach (int hz in new[] { 250, 1000, 4000 })
        {
            Measure($"激励 {hz}Hz", "Hz", hz, hz, hz);
            SignalReading? previous = null;
            foreach (string side in new[] { "L", "R" })
            {
                if (_err && hz == 1000 && side == "R") return;
                double response = hz == 250 ? .96 : hz == 1000 ? 1 : _out ? .658 : .94;
                double peak = (1 + .002 * _station + .004 * _revision) * response * (side == "L" ? 1 : ratio);
                double angle = side == "L" ? -15 : 10;
                Measure($"增益 {side} {hz}Hz", "dB", 19, 21, 20 * Math.Log10(10 * peak), .1);
                var signal = SamplesOf("STEREO", side, "V", 256, 32000, n =>
                {
                    double t = n * Math.PI / 128, a = t * (hz / 125);
                    double harmonics = .01 * thd * (.6 * Math.Cos(2*a) + .8 * Math.Cos(3*a));
                    double residual = noise * (.8 * Math.Cos(11*t) + .6 * Math.Sin(17*t));
                    return .002 + peak * (Math.Cos(a + angle * Math.PI / 180) + harmonics + residual);
                });
                var fft = Spectrum(signal, hz, peak, angle);
                if (hz == 1000)
                {
                    Compare("fft-thd", fft.ThdPercent!.Value, thd, .001);
                    Compare("fft-snr", fft.SnrDb!.Value, snr, .01);
                }
                if (previous != null) Compare("deg", previous.PhaseDifference(fft)!.Value, 25, .01);
                previous = fft;
            }
            Measure($"声道差 {hz}Hz", "dB", 0, .3, -20 * Math.Log10(ratio), hz);
            if (hz == 1000)
            {
                foreach (char side in "LR") Measure("THD" + side, "%", 0, 1, thd, hz);
                foreach (char side in "LR") Measure("信噪比" + side, "dB", 55, 90, snr, hz);
                Measure("相位差", "deg", 24, 26, 25, hz);
            }
        }
        foreach (char side in "LR") Measure("频响偏差" + side, "dB", 0, .75, -20 * Math.Log10(_out ? .658 : .94), 4000);
    }
}
