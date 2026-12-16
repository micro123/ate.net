using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;
using static Ate.Controls.ReadingStyle;

namespace Ate.Controls;

public sealed class TrendPlot : Control
{
    private MeasurementSeries? _series;
    private int[] _points = [];
    private int _cursor;
    private bool _dragging;
    public int First { get; private set; }
    public int Last { get; private set; }
    public double Bottom { get; private set; }
    public double Top { get; private set; }
    public event Action<int>? Seek;
    public event Action? WindowChanged;

    public TrendPlot()
    {
        Focusable = true;
        AccessibleName = "趋势图";
        ToolTipText = "单击或拖动定位，左右键逐点查看，Home / End 到首末点，PageUp / PageDown 缩放";
    }

    public void Show(MeasurementSeries? series, int cursor)
    {
        if (_series == series) { Move(cursor); return; }
        _series = series;
        _cursor = Math.Clamp(cursor, 0, Math.Max(0, (series?.Count ?? 0) - 1));
        Fit();
    }

    public void ShowRange(MeasurementSeries series, int cursor, int first, int last)
    {
        if (first < 0 || last < first || last >= series.Count)
            throw new ArgumentOutOfRangeException(nameof(first));
        _series = series;
        _cursor = Math.Clamp(cursor, first, last);
        SetWindow(first, last - first + 1);
    }

    public void Fit() => SetWindow(0, _series?.Count ?? 0);
    public void Zoom(bool inward)
    {
        if (_series == null) return;
        int size = Last - First + 1;
        int count = inward ? Math.Max(2, (size + 1) / 2) : size * 2;
        SetWindow(_cursor - count / 2, count);
    }

    public void Move(int index)
    {
        if (_series is not { Count: > 0 }) return;
        _cursor = Math.Clamp(index, 0, _series.Count - 1);
        if (_cursor < First || _cursor > Last)
        {
            int count = Last - First + 1;
            SetWindow(_cursor - count / 2, count);
        }
        InvalidateVisual();
    }

    private void SetWindow(int start, int count)
    {
        _points = [];
        if (_series is { Count: > 0 } s)
        {
            count = Math.Min(count, s.Count);
            First = Math.Clamp(start, 0, s.Count - count);
            Last = First + count - 1;
            _points = Envelope(s, First, count);
            Bottom = _points.Min(i => s[i]);
            Top = _points.Max(i => s[i]);
            if (s.Limits is { Valid: true } range)
            {
                Bottom = Math.Min(Bottom, range.Low);
                Top = Math.Max(Top, range.High);
            }
        }
        WindowChanged?.Invoke();
        InvalidateVisual();
    }

    // Send the extrema in their original order. A single excursion must survive a long, flat record.
    internal static int[] Envelope(MeasurementSeries s, int start, int count)
    {
        const int columns = 800;
        if (count <= 2 * columns) return Enumerable.Range(start, count).ToArray();
        var points = new List<int>(2 * columns + 2) { start };
        int end = start + count - 1;
        int step = (count - 2 + columns - 1) / columns;
        for (int i = start + 1; i < end; i += step)
        {
            var (min, max) = s.Extrema(i, Math.Min(end, i + step));
            points.Add(Math.Min(min, max));
            if (min != max) points.Add(Math.Max(min, max));
        }
        points.Add(end);
        return points.ToArray();
    }

    private float X(int i)
    {
        var s = _series!;
        return 7 + (Bounds.Width - 14) * (float)Fraction(s.Position(i), s.Position(First), s.Position(Last));
    }

    private float Y(double value) => Bounds.Height - 9 - (Bounds.Height - 18) * (float)Fraction(value, Bottom, Top);

    private void Locate(float x)
    {
        if (_series == null || _points.Length == 0) return;
        int lo = First, hi = Last;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (X(mid) < x) lo = mid + 1;
            else hi = mid;
        }
        Seek?.Invoke(lo > First && x - X(lo - 1) < X(lo) - x ? lo - 1 : lo);
    }

    protected override void OnPointerDown(PointerEventArgs e)
    {
        base.OnPointerDown(e);
        if (e.Button != PointerButton.Left) return;
        Context?.FocusFromInput(this);
        _dragging = TryCapturePointer();
        Locate(e.LocalPosition.X);
        e.Handled = true;
    }

    protected override void OnPointerMove(PointerEventArgs e)
    {
        base.OnPointerMove(e);
        if (_dragging) { Locate(e.LocalPosition.X); e.Handled = true; }
    }

    protected override void OnPointerUp(PointerEventArgs e)
    {
        base.OnPointerUp(e);
        if (!_dragging) return;
        _dragging = false;
        ReleasePointerCapture();
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost() => _dragging = false;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.IsDown || _series == null) return;
        switch ((Key)e.Key)
        {
            case Key.Left: Seek?.Invoke(Math.Max(0, _cursor - 1)); break;
            case Key.Right: Seek?.Invoke(Math.Min(_series.Count - 1, _cursor + 1)); break;
            case Key.Home: Seek?.Invoke(0); break;
            case Key.End: Seek?.Invoke(_series.Count - 1); break;
            case Key.PageUp: Zoom(true); break;
            case Key.PageDown: Zoom(false); break;
            default: return;
        }
        e.Handled = true;
    }

    protected override void OnRender(RenderContext draw)
    {
        var bounds = Rect.FromSize(Bounds.Size);
        if (_points.Length == 0 || _series is not { } s || bounds.Width < 24 || bounds.Height < 22) return;
        using var clip = draw.Clip(bounds);
        draw.FillRect(bounds, Color.FromRgb(0xF8FBFE));
        if (s.Limits is { Valid: true } limits)
        {
            float high = Y(limits.High), low = Y(limits.Low);
            draw.FillRect(new(0, high, bounds.Width, low - high), Color.FromRgb(0xE1F3EC));
            for (float x = 0; x < bounds.Width; x += 8)
            {
                draw.FillRect(new(x, high, 5, 1), Green);
                if (low != high) draw.FillRect(new(x, low, 5, 1), Green);
            }
        }
        var grid = Color.FromRgb(0xD3E1EA);
        for (int k = 1; k <= 3; k++)
        {
            draw.FillRect(new(7 + (bounds.Width - 14) * k / 4, 0, 1, bounds.Height), grid);
            draw.FillRect(new(0, 9 + (bounds.Height - 18) * k / 4, bounds.Width, 1), grid);
        }
        draw.StrokeRect(bounds, 1, IsFocused ? Blue : grid);
        Point? previous = null;
        foreach (int i in _points)
        {
            if (!double.IsFinite(s[i])) { previous = null; continue; }
            Point p = new(X(i), Y(s[i]));
            if (previous is Point a)
            {
                float dx = p.X - a.X, dy = p.Y - a.Y;
                float length = MathF.Sqrt(dx * dx + dy * dy);
                if (length > .001f)
                {
                    float nx = dy / length, ny = -dx / length;
                    draw.FillTriangle(new(a.X + nx, a.Y + ny), new(a.X - nx, a.Y - ny), new(p.X - nx, p.Y - ny), Blue);
                    draw.FillTriangle(new(a.X + nx, a.Y + ny), new(p.X - nx, p.Y - ny), new(p.X + nx, p.Y + ny), Blue);
                }
            }
            previous = p;
        }
        foreach (int i in _points)
        {
            if (!double.IsFinite(s[i])) continue;
            var state = s.State(i);
            bool alert = state is not (ReadingState.Pass or ReadingState.Unrated);
            if (!alert && _points.Length > 50) continue;
            float radius = _points.Length > 180 ? 1.8f : 3.5f;
            var color = alert ? Describe(state).Ink : Blue;
            draw.FillRoundedRect(new(X(i) - radius, Y(s[i]) - radius, 2 * radius, 2 * radius), alert ? 0 : radius, color);
        }
        float cx = X(_cursor), cy = Y(s[_cursor]);
        draw.FillRect(new(cx - .75f, 0, 1.5f, bounds.Height), Ink);
        if (double.IsFinite(cy))
        {
            draw.FillRoundedRect(new(cx - 6, cy - 6, 12, 12), 6, Color.White);
            draw.FillRoundedRect(new(cx - 4.5f, cy - 4.5f, 9, 9), 4.5f, Describe(s.State(_cursor)).Ink);
        }
    }
}
