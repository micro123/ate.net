using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;
using SimpleSharp.Gui.Text;

namespace Ate.Controls;

/// <summary>Edits a single normalized cycle. The point at phase 1 repeats point 0.</summary>
internal sealed class PeriodicWavePlot : Control
{
    private const float Left = 44, Top = 17, Right = 32, Bottom = 32;
    private float SpanX => Bounds.Width - Left - Right;
    private float SpanY => Bounds.Height - Top - Bottom;
    private double[] _values = [];
    private bool _drawing;
    internal int Index { get; private set; }
    internal ReadOnlySpan<double> Points => _values;
    internal event Action<bool>? Changed;

    internal PeriodicWavePlot()
    {
        Focusable = true;
        AccessibleName = "单周期波形，左右键选择采样点";
        KeyDown += (_,e) =>
        {
            if (!e.IsDown || _values.Length == 0) return;
            switch ((Key)e.Key)
            {
                case Key.Left: Select(Math.Max(0,Index-1)); break;
                case Key.Right: Select(Math.Min(_values.Length-1,Index+1)); break;
                case Key.Home: Select(0); break;
                case Key.End: Select(_values.Length-1); break;
                default: return;
            }
            e.Handled = true;
        };
    }

    internal void Load(ReadOnlySpan<double> values)
    {
        _values = values.ToArray();
        Select(0,true);
    }

    internal void Select(int index, bool changed = false)
    {
        if ((uint)index >= _values.Length) throw new InvalidDataException($"点序号应为 0 至 {_values.Length-1}。");
        Index = index;
        Changed?.Invoke(changed);
        InvalidateVisual();
    }

    internal void Edit(int index, double value)
    {
        if (!double.IsFinite(value) || value is < -1 or > 1) throw new InvalidDataException("归一化值应为 -1 至 1。");
        if ((uint)index >= _values.Length) throw new InvalidDataException($"点序号应为 0 至 {_values.Length-1}。");
        _values[index] = value;
        Select(index,true);
    }

    protected override bool OnHitTest(Point p) => p.X >= Left && p.X <= Left + SpanX && p.Y >= Top && p.Y <= Top + SpanY;

    private void Paint(Point p, bool connect)
    {
        if (_values.Length < 2 || SpanX <= 0 || SpanY <= 0) return;
        int index = (int)Math.Round(Math.Clamp((p.X-Left)/SpanX,0,1)*_values.Length);
        double y = Math.Clamp(1 - 2d*(p.Y-Top)/SpanY,-1,1);
        if (connect && index != _previous)
        {
            double start = _values[_previous % _values.Length];
            int step = Math.Sign(index-_previous);
            for (int i = _previous + step; i != index; i += step)
                _values[i] = start + (y - start) * (i - _previous) / (index - _previous);
        }
        _previous = index;
        Edit(index % _values.Length, y);
    }

    private int _previous;
    protected override void OnPointerDown(PointerEventArgs e)
    {
        base.OnPointerDown(e);
        if (!e.IsCurrent || e.Handled || !IsEffectivelyEnabled || e.Button != PointerButton.Left) return;
        Context?.FocusFromInput(this);
        if (!e.IsCurrent || !TryCapturePointer()) return;
        _drawing = true;
        Paint(e.LocalPosition,false);
        e.Handled = true;
    }

    protected override void OnPointerMove(PointerEventArgs e)
    {
        base.OnPointerMove(e);
        if (!e.IsCurrent || !_drawing) return;
        Paint(e.LocalPosition,true);
        e.Handled = true;
    }

    protected override void OnPointerUp(PointerEventArgs e)
    {
        base.OnPointerUp(e);
        if (!_drawing || e.Button != PointerButton.Left) return;
        Paint(e.LocalPosition,true);
        ReleasePointerCapture();
        _drawing = false;
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost()
    {
        _drawing = false;
        base.OnPointerCaptureLost();
    }

    protected override void OnRender(RenderContext draw)
    {
        if (SpanX < 120 || SpanY < 60 || _values.Length < 2 || Theme?.FontAtScale(1) is not { } face) return;
        var font = face.AtScale(Scale * 13 / face.PixelSize);
        var tick = Color.FromRgb(0x516A80);
        var grid = Color.FromRgb(0xD8E4EE);
        var trace = Color.FromRgb(0x006DB5);
        var wrap = Color.FromRgb(0x078278);
        void Label(string text, float x, float y, float align)
        {
            var layout = TextLayout.Create(font,text,float.PositiveInfinity,scale:Scale);
            draw.DrawText(layout,new(x-layout.Width*align,y-layout.Height/2),tick);
        }
        Rect graph = new(Left,Top,SpanX,SpanY);
        draw.FillRect(graph,Color.FromRgb(0xF7FAFD));
        for (int k=0; k<=4; k++)
        {
            float y = Top + SpanY * k/4, x = Left + SpanX * k/4;
            draw.FillRect(new(Left,y,SpanX,1),k==2 ? Color.FromRgb(0x9EB4CA) : grid);
            draw.FillRect(new(x,Top,1,SpanY),grid);
            Label((1-k*.5).ToString("G",System.Globalization.CultureInfo.InvariantCulture),Left-9,y,1);
            if (SpanX>=220 || k%2==0) Label(k*25 + "%",x,Top+SpanY+16,.5f);
        }
        if (IsFocusVisible) draw.StrokeRect(graph,1,trace);
        Point At(int index) => new(Left + SpanX*index/_values.Length,
            Top + (float)((1 - _values[index%_values.Length]) * SpanY / 2));
        for (int i=0; i<_values.Length; i++)
        {
            Point a = At(i), b = At(i+1);
            float dx = b.X - a.X, dy = b.Y - a.Y;
            float norm = MathF.Sqrt(dx*dx+dy*dy);
            float u = dy / norm * 1.25f, v = -dx / norm * 1.25f;
            var ink = i+1 == _values.Length ? wrap : trace;
            draw.FillTriangle(new(a.X+u,a.Y+v),new(a.X-u,a.Y-v),new(b.X+u,b.Y+v),ink);
            draw.FillTriangle(new(b.X+u,b.Y+v),new(a.X-u,a.Y-v),new(b.X-u,b.Y-v),ink);
            if (SpanX >= _values.Length*9) draw.FillRoundedRect(new(a.X-3,a.Y-3,6,6),3,trace);
        }
        var end = At(_values.Length);
        draw.FillRoundedRect(new(end.X-3,end.Y-3,6,6),3,wrap);
        var point = At(Index);
        draw.FillRoundedRect(new(point.X-6,point.Y-6,12,12),6,Color.White);
        draw.FillRoundedRect(new(point.X-4,point.Y-4,8,8),4,Color.FromRgb(0xD66C11));
    }
}
