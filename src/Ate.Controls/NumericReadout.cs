using SimpleSharp.Gui;
using SimpleSharp.Gui.Measurement;
using static Ate.Controls.ReadingStyle;

namespace Ate.Controls;

public sealed class NumericReadout : SimpleSharp.Gui.Measurement.NumericReadout
{
    internal void Show(string title, string reading, double value, LimitRange limits, string decision, Color ink, string rule) =>
        SetReading(title, value, band: new(limits.Low, limits.High), formatted: reading, state: decision,
            stateColor: ink, valueColor: Ink, rule: rule);

    public void Show(MeasurementSeries s, int index)
    {
        double value = s[index];
        var state = s.State(index);
        var (label, color) = Describe(state, s.ReviewBand);
        string rule;
        MeasurementBand? band = null;
        if (s.Limits is { } range)
        {
            if (range.Valid) band = new(range.Low, range.High);
            var delta = state switch
            {
                ReadingState.Low => range.Low - value, ReadingState.High => value - range.High, _ => 0
            };
            if (delta > 0 && double.IsFinite(delta)) label += $"  {EngineeringText.Format(delta, s.Unit, 7)}";
            if (s.ReviewBand) label = "观察  " + label;
            rule = $"下限  {EngineeringText.Format(range.Low, s.Unit, 12)}     上限  {EngineeringText.Format(range.High, s.Unit, 12)}";
        }
        else
        {
            rule = s.Rule.Length > 0 ? s.Rule : "仅记录读数";
        }
        if (s.Count > 1)
        {
            string where = index == s.Count - 1 ? "末次" : $"第 {index + 1} 点";
            label = $"{where}  {label}";
        }
        SetReading(s.Title, value, s.Unit, band, formatted: EngineeringText.Format(value, s.Unit, 7),
            state: label.TrimEnd(), rule: rule, stateColor: color,
            valueColor: state is ReadingState.Pass or ReadingState.Unrated ? Ink : color);
        Value.ToolTipText = EngineeringText.Format(value, s.Unit, 15);
    }
}
