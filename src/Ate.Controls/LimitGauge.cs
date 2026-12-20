using static Ate.Controls.ReadingStyle;

namespace Ate.Controls;

public sealed class LimitGauge : SimpleSharp.Gui.Measurement.LimitGauge
{
    public void Show(LimitRange range, double value)
    {
        var (status, ink) = Describe(range.Compare(value));
        SetReading(new(range.Low, range.High), value, ink,
            $"{status}    {N(value)}    下限 {range.Low:G}    上限 {range.High:G}");
    }
}
