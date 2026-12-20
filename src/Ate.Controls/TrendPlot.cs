using SimpleSharp.Gui.Measurement;
using static Ate.Controls.ReadingStyle;

namespace Ate.Controls;

public sealed class TrendPlot : SimpleSharp.Gui.Measurement.TrendPlot
{
    private MeasurementSeries? _source;

    public TrendPlot()
    {
        AccessibleName = "趋势图";
        ToolTipText = "单击或拖动定位，左右键逐点查看，Home / End 到首末点，PageUp / PageDown 缩放";
        Highlight = i => _source!.State(i) is ReadingState.Pass or ReadingState.Unrated
            ? null : Describe(_source.State(i)).Ink;
        CursorInk = i => Describe(_source!.State(i)).Ink;
    }

    private static MeasurementBand? Band(MeasurementSeries? series) =>
        series?.Limits is { Valid: true } range ? new(range.Low, range.High) : null;

    public void Show(MeasurementSeries? series, int cursor)
    {
        _source = series;
        SetTrace(series?.Trace, cursor, Band(series));
    }

    public void ShowRange(MeasurementSeries series, int cursor, int first, int last)
    {
        _source = series;
        SetRange(series.Trace, cursor, first, last, Band(series));
    }

    internal static int[] Envelope(MeasurementSeries series, int start, int count) =>
        series.Trace.Envelope(start, count).Select(v => v.Index).ToArray();
}
