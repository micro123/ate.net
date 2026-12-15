using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Mvvm;
using SimpleSharp.SignalProcessing;

namespace Ate;

public sealed partial class ConsoleViewModel
{
    private Trace[] _reviewTraces = [];
    private int _primary, _secondary;
    private SpectrumWindow _window;
    private bool _frequency;
    [Observable] private string _signalPrimary = "主通道";
    [Observable] private string _signalSecondary = "对照通道";
    [Observable] private string _signalWindow = "矩形窗";
    [Observable] private string _filterSamples = "1";
    [Observable] private string _signalMode = "查看频谱";
    [Observable] private string _spectrumInfo = "在历史记录页载入含波形的记录。";
    [Observable] private string _signalMetrics = "";
    [Observable] private ChartData _signalChart = new([]);
    internal event Action? FitSignal;
    private void SetTraces(Trace[] traces)
    {
        _reviewTraces = traces;
        _primary = 0;
        _secondary = traces.Length >= 2 ? 1 : -1;
        FilterSamples = "1";
        AnalyzeSignal();
    }
    [Command] private void NextSignal()
    {
        if (_reviewTraces.Length == 0) return;
        _primary = (_primary + 1) % _reviewTraces.Length;
        if (_primary == _secondary) _secondary = -1;
        AnalyzeSignal();
    }
    [Command] private void NextReference()
    {
        if (_reviewTraces.Length <= 1) return;
        do _secondary = (_secondary + 2) % (_reviewTraces.Length + 1) - 1; while (_secondary == _primary);
        AnalyzeSignal();
    }
    [Command] private void FitAnalysis() => FitSignal?.Invoke();
    [Command] private void ToggleSpectrum()
    {
        _frequency = !_frequency;
        SignalMode = _frequency ? "查看时域" : "查看频谱";
        AnalyzeSignal();
    }
    [Command] private void RotateWindow()
    {
        _window = _window == SpectrumWindow.Rectangular ? SpectrumWindow.Hann : SpectrumWindow.Rectangular;
        SignalWindow = _window == SpectrumWindow.Rectangular ? "矩形窗" : "Hann 窗";
        AnalyzeSignal();
    }
    private static string Display(double? value, string unit = "") => value.HasValue ? $"{value:G7}{unit}" : "—";

    [Command] private void AnalyzeSignal()
    {
        SignalMetrics = "";
        if (_reviewTraces.Length == 0)
        {
            SignalChart = new([]);
            SignalPrimary = "主通道";
            SignalSecondary = "对照通道";
            SpectrumInfo = "在历史记录页载入含波形的记录。";
            return;
        }
        string Name(int index)
        {
            var source = _reviewTraces[index];
            return $"{index + 1}  {source.Channel} {source.Label}".TrimEnd();
        }
        SignalPrimary = "A    " + Name(_primary);
        SignalSecondary = _secondary < 0 ? "B    关闭" : "B    " + Name(_secondary);
        try
        {
            if (!int.TryParse(FilterSamples, out int window)) throw new InvalidDataException("请输入移动平均点数。");
            var a = SignalReading.Analyze(_reviewTraces[_primary], window, _window);
            if (_frequency && a.Spectrum == null) throw new InvalidDataException("频谱至少需要 8 个有效样点。");
            var series = new List<ChartSeries>();
            string Row(string id, SignalReading reading)
            {
                string unit = reading.Source.Unit;
                var plot = _frequency
                    ? new SampledData(reading.Spectrum!.Amplitudes.ToArray(), step: reading.Spectrum.Resolution)
                    : new SampledData(reading.Values, start: reading.Warmup * reading.Source.Period * 1000, step: reading.Source.Period * 1000);
                series.Add(new(id, id + "  " + reading.Source.Channel, plot, unit,
                    Color: SimpleSharp.Gui.Color.FromRgb(id == "A" ? 0x0969BDu : 0xB74D00u)));
                var stats = reading.Statistics;
                return $"{id}   均值 {Display(stats.Mean, unit)}    峰峰值 {Display(stats.PeakToPeak, unit)}    " +
                    $"主频 {Display(reading.Frequency, " Hz")}    幅值 {Display(reading.Amplitude, unit)} RMS    相位 {Display(reading.Phase, "°")}" +
                    (_frequency && reading.ThdPercent.HasValue ?
                        $"    THD {Display(reading.ThdPercent, "%")}    SNR {Display(reading.SnrDb, " dB")}" : "");
            }
            string metrics = Row("A", a);
            string relation = "";
            if (_secondary >= 0)
            {
                var reference = _reviewTraces[_secondary];
                if (!SignalReading.Aligned(a.Source, reference)) relation = "    ·    通道未对齐，仅显示 A";
                else
                {
                    var b = SignalReading.Analyze(reference, window, _window);
                    metrics += "\n" + Row("B", b);
                    relation = $"    ·    B − A  {Display(a.PhaseDifference(b), "°")}" +
                        (a.Source.Unit == reference.Unit ? "" : "    ·    独立纵轴");
                }
            }
            SignalChart = new(series, _frequency ? "Hz" : "ms", new(new(a.Source.Source, 1), ++_chartRevision));
            SignalMetrics = metrics;
            SpectrumInfo = $"{a.Values.Length} 个有效点    Fs {1 / a.Source.Period:G7} Hz    FFT {a.Spectrum?.SampleCount ?? 0} 点" +
                $"    Δf {Display(a.Spectrum?.Resolution, " Hz")}" + relation;
            FitSignal?.Invoke();
        }
        catch (Exception e)
        {
            SpectrumInfo = e.Message;
            SignalChart = new([]);
        }
    }
    private long _chartRevision;
}
