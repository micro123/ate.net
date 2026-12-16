using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using static Ate.Controls.ReadingStyle;

namespace Ate.Controls;

public sealed partial class NumericReadout : ContainerControl
{
    public NumericReadout() => InitializeLayout();
    protected override Size OnMeasure(Size available) => LayoutRoot.Measure(available);
    protected override void OnArrange(Size finalSize) => LayoutRoot.Arrange(Rect.FromSize(finalSize));

    internal void Show(string title, string reading, double value, LimitRange limits, string decision, Color ink, string rule)
    {
        Title.ToolTipText = Title.Text = title;
        Value.ToolTipText = Value.Text = reading;
        Value.Foreground = Ink;
        State.ToolTipText = State.Text = decision;
        State.Foreground = ink;
        Rule.ToolTipText = Rule.Text = rule;
        Gauge.Visible = true;
        Gauge.Show(limits, value);
        Grid.SetRow(Rule, 2);
        Grid.SetRowSpan(Rule, 1);
    }

    public void Show(MeasurementSeries s, int index)
    {
        double value = s[index];
        var state = s.State(index);
        var (label, color) = Describe(state, s.ReviewBand);
        Title.ToolTipText = Title.Text = s.Title;
        Value.Text = $"{N(value)} {s.Unit}".TrimEnd();
        Value.ToolTipText = $"{value:G} {s.Unit}";
        Value.Foreground = state is ReadingState.Pass or ReadingState.Unrated ? Ink : color;
        State.Foreground = color;
        Gauge.Visible = s.Limits != null;
        if (s.Limits is { } range)
        {
            Gauge.Show(range, value);
            var delta = state switch
            {
                ReadingState.Low => range.Low - value, ReadingState.High => value - range.High, _ => 0
            };
            if (delta > 0 && double.IsFinite(delta)) label += $"  {N(delta)} {s.Unit}";
            if (s.ReviewBand) label = "观察  " + label;
            Rule.Text = $"下限  {range.Low:G}     上限  {range.High:G} {s.Unit}";
        }
        else
        {
            Rule.Text = s.Rule.Length > 0 ? s.Rule : "仅记录读数";
        }
        if (s.Count > 1)
        {
            string where = index == s.Count - 1 ? "末次" : $"第 {index + 1} 点";
            label = $"{where}  {label}";
        }
        State.ToolTipText = State.Text = label.TrimEnd();
        Rule.ToolTipText = Rule.Text;
        Grid.SetRow(Rule, Gauge.Visible ? 2 : 1);
        Grid.SetRowSpan(Rule, Gauge.Visible ? 1 : 2);
    }
}
