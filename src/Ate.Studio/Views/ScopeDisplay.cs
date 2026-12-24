using Ate.Controls;
using Ate.Instruments.Zus;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Core;

namespace Ate.Views;

internal sealed partial class ScopeDisplay : ContainerControl
{
    private static readonly Color FirstColor = Color.FromRgb(0x006DCA), SecondColor = Color.FromRgb(0xB45900);
    private Recording? _shown;
    internal ZusWaveform? SelectedWave => _shown?.Waves.ElementAtOrDefault(Math.Max(0, ActiveTrace.SelectedIndex));
    internal sealed record Recording(string Label, ChartData Data, ZusWaveform[] Waves, ChartRange Range, WaveTiming?[] Timing);
    internal Action? SelectionChanged;
    internal bool CanSelect { set => ActiveTrace.IsEnabled = value; }

    internal ScopeDisplay()
    {
        InitializeLayout();
        FirstTraceKey.Foreground = FirstColor;
        SecondTraceKey.Foreground = SecondColor;
        ActiveTrace.SelectionChanged += (_, _) => ShowMetrics();
        ScopePlot.ActiveSeriesChanged += (_, _) =>
        {
            if (_shown?.Waves.Length == 2 && ScopePlot.Data?.Series is { Count: 2 } rows)
                ActiveTrace.SelectedIndex = rows[1].Id == ScopePlot.ActiveSeriesId ? 1 : 0;
        };
    }

    internal static Recording Prepare(string label, CancellationToken token,
        params (string Name, ZusWaveform Wave)[] traces)
    {
        if (traces.Any(t => t.Wave.Unit != traces[0].Wave.Unit))
            throw new InvalidDataException("两路波形单位不同，请分别读取。");
        var data = new ChartData(traces.Select((t, index) =>
        {
            token.ThrowIfCancellationRequested();
            var wave = t.Wave;
            var plot = SampledData.Borrow(wave.Samples, wave.FirstSeconds, 1 / wave.SampleRateHz);
            return new ChartSeries(t.Name, t.Name, plot, wave.Unit, Color: index == 0 ? FirstColor : SecondColor);
        }), "s");
        double low = traces.Min(t => t.Wave.Statistics.Minimum!.Value), high = traces.Max(t => t.Wave.Statistics.Maximum!.Value);
        double margin = high > low ? (high - low) * .08 : traces[0].Wave.VoltsPerDivision;
        var range = new ChartRange(low - margin, high + margin);
        token.ThrowIfCancellationRequested();
        return new Recording(label, data, traces.Select(t => t.Wave).ToArray(), range,
            traces.Select(t => ScopeCommands.Timing(t.Wave, token)).ToArray());
    }

    internal void Fit()
    {
        if (_shown == null) return;
        ScopePlot.Fit();
        ScopePlot.SetChannelRange(_shown.Data.Series[0].Id, _shown.Range);
    }

    internal void ShowRecording(Recording recording)
    {
        int selected = ActiveTrace.SelectedIndex == 1 && recording.Waves.Length == 2 ? 1 : 0;
        _shown = recording;
        ScopePlot.Axes = null;
        ScopePlot.Data = recording.Data;
        // Keep both channels at the same scale when fitting and when the user zooms.
        var axis = new WaveformAxisOverrides
        {
            LabelPosition = WaveformLabelPosition.Outside,
            AutoSiPrefix = true,
            Formatter = value => value.ToString("0.##########", System.Globalization.CultureInfo.InvariantCulture),
            ShowBoundaryLabels = false
        };
        ScopePlot.Axes = new(new() { Overrides = axis }, new()
        {
            Overrides = axis, RangeSource = new(recording.Range, WaveformRangeQuantity.Value, recording.Waves[0].Unit)
        }, graticule: new() { ShowMinor = false });
        var series = recording.Data.Series;
        ActiveTrace.Items = series.Select(s => "统计 / 导出 " + s.Name).ToArray();
        ActiveTrace.SelectedIndex = selected;
        ActiveTrace.Visible = series.Count > 1;
        FirstTraceKey.Text = series.Count > 1 ? "━ " + series[0].Name : "";
        SecondTraceKey.Text = series.Count > 1 ? "━ " + series[1].Name : "";
        ShowMetrics();
        EmptyScope.Visible = false;
        ScopePlot.Visible = true;
        Fit();
        ScopeHeading.Text = recording.Label;
    }

    private void ShowMetrics()
    {
        if (SelectedWave is not { } wave || ScopePlot.Data == null) return;
        int index = Math.Max(0, ActiveTrace.SelectedIndex);
        ScopePlot.ActiveSeriesId = ScopePlot.Data.Series[index].Id;
        ScopeSamples.Text = $"{wave.Samples.Length:N0} 点    {ScopeCommands.Rate(wave.SampleRateHz)}";
        string Value(double? n) => EngineeringText.Format(n, wave.Unit);
        var timing = _shown!.Timing[index];
        ScopeFrequency.Text = ScopeCommands.Frequency(timing);
        ScopeSpan.Text = Value(wave.Statistics.PeakToPeak);
        ScopeSpan.ToolTipText = $"最小值 {Value(wave.Statistics.Minimum)}    最大值 {Value(wave.Statistics.Maximum)}";
        ScopeRms.Text = Value(wave.Statistics.Rms);
        ScopeMean.Text = Value(wave.Statistics.Mean);
        ScopeDuty.Text = ScopeCommands.Duty(timing);
        SelectionChanged?.Invoke();
    }

    protected override Size OnMeasure(Size available) => LayoutRoot.Measure(available);
    protected override void OnArrange(Size finalSize) => LayoutRoot.Arrange(Rect.FromSize(finalSize));
}
