using System.Globalization;

namespace Ate;

// Display only. Never feed a scaled label back into editors, limits, exports or instrument commands.
internal static class EngineeringText
{
    private static readonly string[] Prefix = ["y", "z", "a", "f", "p", "n", "µ", "m", "", "k", "M", "G", "T", "P", "E", "Z", "Y"];
    private const int Base = 8;

    internal static string Position(MeasurementSeries series, int index) =>
        series.PeriodMs == null && !series.HasOriginalTimes ? series.Axis(index) : Format(series.Position(index) / 1000, "s", 8);

    internal static string Limits(double low, double high, string unit)
    {
        var left = Format(low, unit, 15);
        var right = Format(high, unit, 15);
        int i = left.IndexOf(' '), j = right.IndexOf(' ');
        if (i >= 0 && j >= 0 && left[i..] == right[j..])
            return $"[{left[..i]}, {right[..j]}]{left[i..]}";
        return $"[{left}, {right}]";
    }

    internal static string Format(double? reading, string unit, int digits = 6)
    {
        if (reading is not double n || !double.IsFinite(n)) return "—";
        if (n == 0) return ("0 " + unit).TrimEnd();
        string spec = $"G{digits}";
        var culture = CultureInfo.InvariantCulture;
        int prefix = Base;
        if (!Supported(unit))
        {
            // An existing scale such as mV or kHz is part of the value. Do not add a second prefix.
            int p = unit.Length > 1 ? Array.IndexOf(Prefix, unit[0] is 'u' or 'μ' ? "µ" : unit[..1]) : -1;
            if (p < 0 || !Supported(unit[1..])) return (n.ToString(spec, culture) + " " + unit).TrimEnd();
            prefix = p;
            unit = unit[1..];
        }

        while (Math.Abs(n) >= 1000 && prefix < Prefix.Length - 1) { n /= 1000; prefix++; }
        while (Math.Abs(n) < 1 && prefix > 0) { n *= 1000; prefix--; }
        string text = n.ToString(spec, culture);
        if (text is "1000" or "-1000" && prefix < Prefix.Length - 1)
        {
            text = n < 0 ? "-1" : "1";
            prefix++;
        }
        return $"{text} {Prefix[prefix]}{unit}";
    }

    private static bool Supported(string unit) => unit is "Sa/s" or "s" or "s/div" or "Hz" or "V" or "V/div"
        or "Vpp" or "Vrms" or "A" or "W" or "Ω" or "F" or "H" or "Wh" or "var";
}
