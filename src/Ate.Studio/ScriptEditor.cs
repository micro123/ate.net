using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Properties;
using SimpleSharp.Gui.Rendering;
using SimpleSharp.Gui.Text;

namespace Ate;

// The TextBox remains the editor, including its native selection, IME and undo.
// Its parent owns scrolling so hit testing and the gutter use the same text layout.
public sealed class ScriptEditor : TextBox
{
    private TextLayout? _layout;
    private FontFace? _font;
    private float _scale;
    private SourceSpan[] _spans = [];
    private const float Gutter = 66;
    private int[] _markers = [];
    private bool _json;
    private bool _csharp;
    internal bool CSharp
    {
        get => _csharp;
        set { if (_csharp != value) { _csharp = value; _layout = null; InvalidateMeasure(); } }
    }
    private bool _revealPending;
    private ScrollViewer? View => Parent as ScrollViewer;
    internal event Action<int>? BreakpointRequested;
    internal event Action? CompletionRequested;
    internal event Action<string>? SymbolRequested;
    internal event Action<string>? EditorMessage;
    internal int ActiveLine => (LayoutText()?.LineIndexFor(CaretIndex) ?? 0) + 1;
    internal int Breakpoint { get; private set; }
    internal void ShowBreakpoints(int active, int[] markers)
    {
        if (active == Breakpoint && markers.SequenceEqual(_markers)) return;
        Breakpoint = active;
        _markers = markers;
        InvalidateVisual();
    }
    internal bool Json
    {
        get => _json;
        set { if (_json != value) { _json = value; _layout = null; InvalidateMeasure(); } }
    }

    public ScriptEditor()
    {
        AcceptsReturn = true;
        Padding = new Thickness(Gutter + 10, 8, 14, 12);
        BackgroundColor = Color.White;
        BorderColor = Color.White;
        Foreground = Color.Transparent;
        CaretColor = Color.FromRgb(0x152B3E);
        CornerRadius = 0;
    }

    protected override bool ShowsVerticalScrollBar => false;

    private TextLayout? LayoutText()
    {
        var font = Theme?.FontAtScale(Scale);
        if (font == null) return null;
        if (_layout == null || _layout.Text != Text || _font != font || _scale != Scale)
        {
            _scale = Scale;
            _font = font;
            _layout = TextLayout.Create(font, Text, float.PositiveInfinity, scale: Scale);
            _spans = (CSharp ? SourceSyntax.ScanCSharp(Text) : SourceSyntax.Scan(Text, Json)).ToArray();
        }
        return _layout;
    }

    protected override Size OnMeasure(Size available)
    {
        var layout = LayoutText();
        return layout == null ? base.OnMeasure(available) :
            new(layout.Width + Padding.Horizontal + 8, layout.Height + Padding.Vertical + 4);
    }

    internal Rect CaretRect()
    {
        var layout = LayoutText();
        if (layout == null) return Rect.Empty;
        var line = layout.Lines[layout.LineIndexFor(CaretIndex)];
        return new(Padding.Left + layout.CaretX(CaretIndex), Padding.Top + line.Y, 2, line.Height);
    }

    internal void Reveal()
    {
        if (_revealPending || !IsAttached) return;
        _revealPending = true;
        Application.Current!.Dispatcher.TryPost(() =>
        {
            _revealPending = false;
            if (!IsEffectivelyVisible || View is not { } view || !IsAttached) return;
            var caret = CaretRect();
            float y = view.VerticalOffset, x = view.HorizontalOffset;
            if (caret.Y < y) view.VerticalOffset = caret.Y - Math.Min(4 * caret.Height + 8, view.ViewportHeight / 3);
            else if (caret.Bottom + 5 > y + view.ViewportHeight) view.VerticalOffset = caret.Bottom + 5 - view.ViewportHeight;
            if (caret.X < x + Gutter + 6) view.HorizontalOffset = caret.X - Gutter - 10;
            else if (caret.Right + 8 > x + view.ViewportWidth) view.HorizontalOffset = caret.Right + 8 - view.ViewportWidth;
        });
    }

    internal void GoTo(int start, int length)
    {
        Context?.TryFocus(this);
        Select(start, length);
        Reveal();
    }

    internal bool SelectLine(int line)
    {
        if (LayoutText() is not { } layout || line < 1 || line > layout.Lines.Count) return false;
        var row = layout.Lines[line - 1];
        GoTo(row.Start, row.End - row.Start);
        return true;
    }

    protected override bool TryPrepareTextEdit(int start, int end, string replacement, out string text, out int caret)
    {
        if (!base.TryPrepareTextEdit(start, end, replacement, out text, out caret)) return false;
        if (System.Text.Encoding.UTF8.GetByteCount(text) <= 65536) return true;
        EditorMessage?.Invoke("文件不能超过 64 KiB，已取消本次输入。");
        return false;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.IsDown && !e.Handled && e.IsCurrent && PreeditText.Length == 0)
        {
            if (CSharp && !IsReadOnly && (e.Key == (int)Key.F12 && e.Modifiers == 0 ||
                e.Key == (int)Key.Space && e.Modifiers == (uint)(KeyModifiers.Ctrl | KeyModifiers.Shift)))
            {
                e.Handled = true;
                SymbolRequested?.Invoke(e.Key == (int)Key.F12 ? "definition" : "signature");
                return;
            }
            if (e.Key == (int)Key.F9 && !Json && !IsReadOnly)
            {
                e.Handled = true;
                BreakpointRequested?.Invoke(ActiveLine);
                return;
            }
            if (e.Key == (int)Key.Space && e.Modifiers == (uint)KeyModifiers.Ctrl && !IsReadOnly)
            {
                e.Handled = true;
                CompletionRequested?.Invoke();
                return;
            }
        }
        base.OnKeyDown(e);
        if (e.Handled) Reveal();
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        Foreground = PreeditText.Length == 0 ? Color.Transparent : Color.FromRgb(0x152B3E);
        Reveal();
    }

    protected override void OnLostFocus()
    {
        base.OnLostFocus();
        Foreground = Color.Transparent;
    }

    protected override void OnPointerDown(PointerEventArgs e)
    {
        if (e.Button == PointerButton.Left && !e.Handled && e.LocalPosition.X < (View?.HorizontalOffset ?? 0) + Gutter &&
            LayoutText() is { } layout)
        {
            float y = e.LocalPosition.Y - Padding.Top;
            int index = FirstRow(layout, y);
            var row = layout.Lines[index];
            if (y >= row.Y && y < row.Y + row.Height)
            {
                GoTo(row.Start, 0);
                if (!IsReadOnly && !Json) BreakpointRequested?.Invoke(index + 1);
            }
            e.Handled = true;
            return;
        }
        base.OnPointerDown(e);
    }

    private static int FirstRow(TextLayout layout, float y)
    {
        int lo = 0, hi = layout.Lines.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (layout.Lines[mid].Y <= y) lo = mid;
            else hi = mid - 1;
        }
        return lo;
    }

    protected override void OnRender(RenderContext draw)
    {
        base.OnRender(draw);
        if (LayoutText() is not { } layout || _font == null || View is not { } view) return;
        float x = view.HorizontalOffset, y = view.VerticalOffset;
        float bottom = y + view.ViewportHeight;
        draw.FillRect(new(x, y, Gutter, view.ViewportHeight), Color.FromRgb(0xF5F8FB));
        draw.FillRect(new(x + Gutter - 1, y, 1, view.ViewportHeight), Color.FromRgb(0xDAE3EB));
        int first = FirstRow(layout, y - Padding.Top);
        int span = 0;
        var active = layout.LineIndexFor(CaretIndex);
        for (int i = first; i < layout.Lines.Count; i++)
        {
            var line = layout.Lines[i];
            float top = line.Y + Padding.Top;
            if (top >= bottom) break;
            var number = TextLayout.Create(_font, (i + 1).ToString(), float.PositiveInfinity, scale: Scale);
            if (i == active && IsFocused)
                draw.FillRect(new(x + 1, top, Gutter - 2, line.Height), Color.FromRgb(0xDCECFB));
            draw.DrawText(number, new(x + Gutter - 9 - number.Width, top), Color.FromRgb(0x58738D));
            if (!Json && _markers.Contains(i + 1))
                draw.FillRoundedRect(new(x + 6, top + (line.Height - 11) / 2, 11, 11), 6, Color.FromRgb(0xC12A3A));
            if (line.Text.Length == 0 || PreeditText.Length != 0) continue;
            using var clip = draw.Clip(new(x + Gutter, top, Math.Max(0, view.ViewportWidth - Gutter), line.Height));
            var row = TextLayout.Create(_font, line.Text, float.PositiveInfinity, scale: Scale);
            Point origin = new(Padding.Left, top);
            int cursor = line.Start;
            void Paint(int start, int end, Color color)
            {
                if (start >= end) return;
                if (IsFocused && SelectionLength > 0 && start < SelectionStart + SelectionLength && end > SelectionStart)
                {
                    Paint(start, SelectionStart, color);
                    Paint(SelectionStart + SelectionLength, end, color);
                    return;
                }
                int a = start - line.Start, b = end - line.Start;
                if (row.Text.Length > 1024)
                {
                    var tokenX = origin.X + row.CaretX(a);
                    if (tokenX > x + view.ViewportWidth) return;
                    var piece = TextLayout.Create(_font, Text[start..end], float.PositiveInfinity, scale: Scale);
                    draw.DrawText(piece, new(tokenX, top), color);
                }
                else draw.DrawText(row, origin, Color.Transparent, a, b, color);
            }
            var ink = Color.FromRgb(0x172C40);
            while (span < _spans.Length && _spans[span].End <= line.Start) span++;
            for (int j = span; j < _spans.Length && _spans[j].Start < line.End; j++)
            {
                var run = _spans[j];
                int a = Math.Max(line.Start, run.Start), b = Math.Min(line.End, run.End);
                Paint(cursor, a, ink);
                Paint(a, b, SourceSyntax.Ink(run.Kind));
                cursor = b;
            }
            Paint(cursor, line.End, ink);
        }
    }
}
