using SimpleSharp.Gui;

namespace Ate.Controls;

internal static class ReadingStyle
{
    internal static readonly Color Ink = Color.FromRgb(0x173550);
    internal static readonly Color Muted = Color.FromRgb(0x4C657B);
    internal static readonly Color Blue = Color.FromRgb(0x0966AF);
    internal static readonly Color Red = Color.FromRgb(0xB42F20);
    internal static readonly Color Green = Color.FromRgb(0x086B56);
    internal static readonly Color Amber = Color.FromRgb(0x925100);

    internal static (string Label, Color Ink) Describe(ReadingState state, bool review = false) => state switch
    {
        ReadingState.Low => ("偏低", Red), ReadingState.High => ("偏高", Red),
        ReadingState.Fail => ("超限", Red), ReadingState.Review => ("待复核", Amber),
        ReadingState.Pass => (review ? "范围内" : "合格", Green),
        ReadingState.Missing => ("无数据", Muted), _ => ("未设限", Muted)
    };

    internal static string N(double value) => double.IsFinite(value) ? value.ToString("G7") : "—";
    // The half-scale form also works when high - low overflows.
    internal static double Fraction(double value, double low, double high)
    {
        if (low == high) return value < low ? 0 : value > high ? 1 : .5;
        double width = high - low;
        return double.IsFinite(width) ? (value - low) / width :
            (value / 2 - low / 2) / (high / 2 - low / 2);
    }
}
