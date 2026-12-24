using System.Globalization;
using Ate.Controls;
using Ate.Desktop;
using Ate.Instruments.Zus;
using Ate.Visual;

namespace Ate;

internal static class ScopeCommands
{
    internal static ZusScope Endpoint(string host, string port) =>
        new(host.Trim(), int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0);

    internal static string Status(ZusStatus state) =>
        $"{state.Model}    运行 {state.RunMode}    触发 {state.Trigger}    {Rate(state.SampleRateHz)}    {state.Depth:N0} 点    " +
        string.Join("    ", state.Channels.Select(c => $"CH{c.Number} {c.Coupling ?? "关"}"));

    internal static string Rate(double hz) => EngineeringText.Format(hz, "Sa/s", 7);

    internal static string Error(Exception error) => InstrumentMessages.Scope(error);

    internal static async Task<int> RunAsync(string[] args)
    {
        using var stop = new CancellationTokenSource();
        void Cancel(object? _, ConsoleCancelEventArgs e) { e.Cancel = true; stop.Cancel(); }
        Console.CancelKeyPress += Cancel;
        try
        {
            if (args is ["probe", var host, ..] && args.Length <= 3)
            {
                var status = await Endpoint(host, args.ElementAtOrDefault(2) ?? "5025").ProbeAsync(stop.Token);
                Console.WriteLine(Status(status));
                Console.WriteLine($"时基 {EngineeringText.Format(status.SecondsPerDivision, "s/div", 7)}");
                foreach (var ch in status.Channels.Where(c => c.Enabled))
                    Console.WriteLine($"CH{ch.Number}    {ch.Coupling}    {EngineeringText.Format(ch.Scale, "V/div", 7)}    " +
                        $"偏置 {EngineeringText.Format(ch.Offset, "V", 7)}");
                return 0;
            }
            ZusWaveform wave;
            if (args is ["capture", var address, "CH1" or "CH2" or "CH3" or "CH4", "screen" or "memory",
                    var file, ..] && args.Length <= 6)
            {
                if (!file.EndsWith(".wfm", StringComparison.OrdinalIgnoreCase) || File.Exists(file))
                    throw new InvalidDataException("请指定尚不存在的 .wfm 文件。");
                var source = args[3] == "memory" ? ZusSource.Memory : ZusSource.Screen;
                var capture = await Endpoint(address, args.ElementAtOrDefault(5) ?? "5025")
                    .CaptureAsync(args[2][2] - '0', source, stop.Token);
                wave = capture.Waveform;
                await wave.SaveAsync(file, stop.Token);
                Console.WriteLine($"{capture.Model}  {capture.RunMode}  {args[2]}  {capture.Channel.Coupling}  {source}");
            }
            else if (args is ["inspect", _] or ["csv", _, _])
            {
                wave = await ZusWaveform.OpenAsync(args[1], stop.Token);
                if (args[0] == "csv") await wave.ExportCsvAsync(args[2], stop.Token);
            }
            else
            {
                Console.Error.WriteLine("用法  --zus-scope probe <host> [port]\n" +
                    "      --zus-scope capture <host> CH1|CH2|CH3|CH4 screen|memory <new.wfm> [port]\n" +
                    "      --zus-scope inspect <file.wfm>\n      --zus-scope csv <file.wfm> <new.csv>");
                return 2;
            }
            var stats = wave.Statistics;
            var timing = Timing(wave, stop.Token);
            string Value(double? value) => EngineeringText.Format(value, wave.Unit, 7);
            Console.WriteLine($"{wave.Device}  {wave.Samples.Length} 点  {Rate(wave.SampleRateHz)}  " +
                $"峰峰值 {Value(stats.PeakToPeak)}  均值 {Value(stats.Mean)}  " +
                $"RMS {Value(stats.Rms)}  估算频率 {Frequency(timing)}  正占空比 {Duty(timing)}");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(stop.IsCancellationRequested ? "已取消。" : Error(e));
            return 1;
        }
        finally { Console.CancelKeyPress -= Cancel; }
    }

    internal static WaveTiming? Timing(ZusWaveform wave, CancellationToken token = default) =>
        WaveTiming.Measure(wave.Samples.Span, wave.SampleRateHz, wave.Statistics, token);
    internal static string Frequency(WaveTiming? timing) => EngineeringText.Format(timing?.FrequencyHz, "Hz");
    internal static string Duty(WaveTiming? timing) => timing?.DutyCyclePercent is double pct ? $"{pct:F2} %" : "—";
}
