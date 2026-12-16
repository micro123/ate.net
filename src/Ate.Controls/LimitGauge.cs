using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;
using static Ate.Controls.ReadingStyle;

namespace Ate.Controls;

public sealed class LimitGauge : Control
{
    private LimitRange _range;
    private double _value;
    private Color _ink;

    public void Show(LimitRange range, double value)
    {
        _range = range;
        _value = value;
        var (status, ink) = Describe(range.Compare(value));
        _ink = ink;
        AccessibleName = ToolTipText = $"{status}    {N(value)}    下限 {range.Low:G}    上限 {range.High:G}";
        InvalidateVisual();
    }

    protected override void OnRender(RenderContext draw)
    {
        if (!_range.Valid || Bounds.Width < 24 || Bounds.Height < 12) return;
        float w = Bounds.Width - 12, y = Bounds.Height / 2 + 1;
        float start = 6 + w * .17f, end = 6 + w * .83f;
        if (_range.Low == _range.High) start = end = 6 + w / 2;
        draw.FillRoundedRect(new(6, y - 3, w, 6), 3, Color.FromRgb(0xF8D9D3));
        draw.FillRect(new(start, y - 3, end - start, 6), Color.FromRgb(0x7FCEB6));
        draw.FillRect(new(start - 1, y - 5, 2, 10), Green);
        draw.FillRect(new(end - 1, y - 5, 2, 10), Green);
        if (!double.IsFinite(_value)) return;
        float x = _range.Low == _range.High
            ? _value < _range.Low ? 6 : _value > _range.High ? 6 + w : start
            : (float)Math.Clamp(start + (end - start) * Fraction(_value, _range.Low, _range.High), 6, w + 6);
        draw.FillRect(new(x - 1.5f, y - 4, 3, 10), _ink);
        draw.FillTriangle(new(x - 5, y - 9), new(x + 5, y - 9), new(x, y - 3), _ink);
    }
}
