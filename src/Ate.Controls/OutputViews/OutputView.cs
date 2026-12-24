using Ate.Outputs;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Text;
using SimpleSharp.TestEngine;
using static Ate.Controls.ReadingStyle;

namespace Ate.Controls;

// Only the selected public value, optional immutable series and display parameters reach the control.
public sealed record ViewContent(string Title, OutputCell Cell, string? View = null, string[]? Columns = null,
    int? Precision = null, string Origin = "", MeasurementSeries? Series = null, int Cursor = -1,
    int First = 0, int Last = -1, string? Selected = null, string Filter = "", string[]? OnlyKeys = null);

public sealed partial class OutputView : ContainerControl
{
    private readonly Stack<ViewContent> _parents = new();
    private ViewContent? _content;
    private bool _binding;
    private int _page;
    public event Action<string?>? RowChanged;
    public event Action<int>? CursorChanged;
    public event Action<string>? FilterChanged;
    public event Action<OutputCell>? ChannelOpened;
    public event Action? ChannelClosed;
    public string? Selected => Table.SelectedIndex >= 0 ? Table.SelectedKey : null;
    public string Filter { get => Search.Text; set => Search.Text = value; }
    public string Text => string.Join("   ", new[] { Heading.Text, Tag.Text, Reading.Visible ? Reading.Text : "",
        Empty.Visible ? Empty.Text : "", Footnote.Text }.Where(s => s.Length > 0));
    public Button DesignHandle => Grip;
    private bool _design;
    public bool Designing
    {
        set { _design = value; PlaceHandle(); }
    }
    private void PlaceHandle()
    {
        Grip.Visible = _design && _parents.Count == 0;
        Heading.Margin = Instrument.Title.Margin = new(Grip.Visible ? 28 : 0,0,0,0);
    }
    public bool Highlighted
    {
        set => Frame.BorderColor = value ? Blue : Color.FromRgb(0xCADAE6);
    }

    public OutputView()
    {
        InitializeLayout();
        Plot.Seek += index =>
        {
            if (_parents.Count == 0) CursorChanged?.Invoke(index);
            else Move(index);
        };
        Plot.WindowChanged += Axes;
        Instrument.Value.Observe(BoundsProperty, e =>
        {
            if (e.OldValue.Width != e.NewValue.Width) FitGaugeValue();
        });
        Table.Observe(BoundsProperty,e =>
        {
            if (e.OldValue.Width != e.NewValue.Width) FitTable(e.NewValue.Width);
        });
        Table.SelectionChanged += (_, _) => { if (!_binding) Selection(); };
        Table.KeyDown += (_, e) =>
        {
            if (!e.IsDown || e.Handled) return;
            if (e.Key == (int)Key.Enter && OpenItem.Visible && OpenItem.IsEnabled) { Open(); e.Handled = true; }
            if (e.Key == (int)Key.Escape && BackItem.Visible) { Back(); e.Handled = true; }
        };
        Search.Observe(TextBox.TextProperty, _ =>
        {
            if (_binding || _content == null) return;
            var prior = Selected;
            Redraw(_content with { Filter = Search.Text, Selected = prior });
            if (_parents.Count > 0) return;
            FilterChanged?.Invoke(Search.Text);
            if (prior != Selected) RowChanged?.Invoke(Selected);
        });
        Search.KeyDown += (_, e) =>
        {
            if (e.IsDown && e.Key == (int)Key.Escape) { Search.Text = ""; e.Handled = true; }
        };
        Clear();
    }

    protected override Size OnMeasure(Size available) => LayoutRoot.Measure(available);
    protected override void OnArrange(Size finalSize) => LayoutRoot.Arrange(Rect.FromSize(finalSize));

    private void Clear()
    {
        _connection?.Dispose();
        _connection = null;
        DomainContent.Visible = SwitchViewer.Visible = false;
        _columns = [];
        _rows = [];
        Table.ClearSelection();
        Chart.Visible = false;
        Plot.Show(null, 0);
        Reading.Visible = Instrument.Visible = Dial.Visible = Linear.Visible = Chart.Visible = Table.Visible =
            Search.Visible = Completed.Visible = OpenItem.Visible = Previous.Visible = Following.Visible = false;
        BackItem.Visible = _parents.Count > 0;
        PlaceHandle();
        Heading.Text = Tag.Text = Footnote.Text = "";
        Tag.Foreground = Blue;
        Footnote.Foreground = Muted;
        Surface.RowSpec = "30,*,22";
        Empty.Visible = true;
        Empty.Text = "等待数据";
    }

    public void Show(ViewContent content)
    {
        _parents.Clear();
        _page = 0;
        Redraw(content);
    }

    private void Redraw(ViewContent data)
    {
        var cell = data.Cell;
        var mode = ViewCatalog.Match(cell.Type, data.View).Key;
        _binding = true;
        try
        {
            _content = data with { View = mode };
            Clear();
            Heading.ToolTipText = Heading.Text = data.Title;
            AccessibleName = data.Title;
            Search.Text = data.Filter;
            Footnote.Text = data.Origin;
            if (!cell.HasValue) Empty.Text = OutputText.Format(cell);
            if (ShowDomain(data)) return;
            if (_viewerFailed && _parents.Count == 0)
            {
                const string warning = "专用视图不可用，已切换通用视图";
                if (!data.Origin.StartsWith(warning, StringComparison.Ordinal))
                    data = data with { Origin = Join(warning, data.Origin) };
                _content = data with { View = mode };
                Footnote.Text = data.Origin;
            }
            if (mode is "table" or "record") { ShowTable(cell, data); return; }
            if (!cell.HasValue) return;
            if (cell.Type.Trace)
            {
                if (data.Series is not { Count: > 0 } series)
                {
                    Empty.Text = cell.Reason != "" ? cell.Reason : data.Series == null ? "正在读取通道…" : "暂无采样";
                    return;
                }
                if (series.Unit != cell.Type.Unit || series.PeriodMs.HasValue != cell.Type.TimeAxis)
                    throw new InvalidDataException("通道与视图的单位或时间依据不符");
                int last = data.Last < 0 ? series.Count - 1 : data.Last;
                if (data.First < 0 || last >= series.Count || data.First > last)
                {
                    Empty.Text = "范围内暂无采样";
                    return;
                }
                if (mode == "samples") { Samples(series, data, last); return; }
                if (mode == "alerts") { Alerts(series, data); return; }
                if (mode == "trend")
                {
                    Empty.Visible = false;
                    Chart.Visible = true;
                    int cursor = data.Cursor < 0 ? last : Math.Clamp(data.Cursor, data.First, last);
                    Plot.ShowRange(series, cursor, data.First, last);
                    Move(cursor);
                    return;
                }
                int sample = mode == "cursor" ? data.Cursor : series.Count - 1;
                if ((uint)sample >= series.Count) { Empty.Text = "请移动游标"; return; }
                var (decision, color) = Describe(series.State(sample));
                Number(data, mode, series[sample], decision, color,
                    (mode == "cursor" ? "游标  " : "末次  ") + Axis(series, sample));
                return;
            }
            if (cell.Type.Kind == OutputKind.Measurement)
            {
                var v = cell.Value!.Fields;
                var state = Enum.Parse<TestVerdict>(v["verdict"].Text!);
                string source = v["source"].Text!;
                Number(data, mode, v["value"].Kind == TestValueKind.Null ? null : v["value"].Number,
                    OutputText.Verdict(state), ColorFor(state), Join(source, v["reason"].Text!));
                return;
            }
            if (cell.Type.Numeric) { Number(data, mode, cell.Value!.Number, "", Muted, ""); return; }
            Reading.Visible = true;
            Empty.Visible = false;
            Reading.Foreground = cell.Type.Kind == OutputKind.Verdict ? ColorFor(Enum.Parse<TestVerdict>(cell.Value!.Text!)) : Ink;
            Reading.FontSize = mode is "text" or "evidence" ? 16 : 23;
            Reading.ToolTipText = Reading.Text = OutputText.Format(cell, data.Precision);
            if (mode == "progress" && cell.Value!.Fields["total"] is { Kind: TestValueKind.Number, Number: > 0 } total)
            {
                Completed.Visible = true;
                Completed.Value = (float)(cell.Value.Fields["done"].Number / total.Number);
            }
            if (cell.Type.Kind == OutputKind.Evidence)
                Footnote.Text = Join(cell.Value!.Fields["source"].Text!, data.Origin);
        }
        finally
        {
            _binding = false;
            Footnote.ToolTipText = Footnote.Text;
            Tag.ToolTipText = Tag.Text;
        }
    }

    private static string Join(params string[] parts) => string.Join("   ·   ", parts.Where(p => p.Length > 0));
    private static Color ColorFor(TestVerdict state) => state switch
    {
        TestVerdict.Pass => Green, TestVerdict.Fail => Red, TestVerdict.Indeterminate => Amber, _ => Muted
    };
    private void FitGaugeValue()
    {
        var label = Instrument.Value;
        float room = label.Bounds.Width - 2;
        if (!Instrument.Visible || room <= 0 || (label.Font ?? Theme?.FontAtScale(1)) is not { } face) return;
        const float preferred = 26;
        var font = face.AtScale(Scale * preferred / face.PixelSize);
        float width = TextLayout.Create(font, label.Text, float.PositiveInfinity, scale: Scale).Width;
        // Keep the unit attached to the value. Very long custom units retain the text tooltip and overflow scrolling.
        label.FontSize = width <= room ? preferred : Math.Max(14, MathF.Floor(preferred * room / width));
    }

    private void Number(ViewContent data, string mode, double? number, string decision, Color color, string source)
    {
        var t = data.Cell.Type;
        string rule = t.Limits?.Describe(t.Unit) ?? "";
        Tag.Text = decision;
        Tag.Foreground = color;
        Empty.Visible = false;
        Footnote.Text = Join(source, rule, data.Origin);
        string text = number is double n && double.IsFinite(n)
            ? OutputText.Quantity(n, t.Unit, data.Precision) : "—";
        if (number is double value && double.IsFinite(value))
        {
            if (mode == "gauge" && t.Limits is { Low: double low, High: double high })
            {
                Surface.RowSpec = "0,*,22";
                Instrument.Visible = true;
                Instrument.Show(data.Title, text, value, new(low, high), decision, color, rule);
                FitGaugeValue();
                Footnote.Text = Join(source, data.Origin);
                return;
            }
            if (mode is "dial" or "linear" && t.DisplayRange is { Low: double min, High: double max })
            {
                MeasurementValue gauge = mode == "dial" ? Dial : Linear;
                gauge.Visible = true;
                gauge.Minimum = min;
                gauge.Maximum = max;
                gauge.Precision = Math.Clamp(data.Precision ?? 3, 0, 9);
                gauge.Unit = t.Unit;
                gauge.Value = value;
                gauge.Quality = MeasurementQuality.Valid;
                Footnote.Text = Join($"量程 {min:G} – {max:G} {t.Unit}", Footnote.Text);
                return;
            }
        }
        Reading.Foreground = Ink;
        Reading.Visible = true;
        Reading.FontSize = mode == "text" ? 16 : text.Length > 13 ? 19 : 25;
        Reading.ToolTipText = Reading.Text = text;
    }

    public void Move(int index)
    {
        if (_content?.Series is not { } s || (uint)index >= s.Count) return;
        _content = _content with { Cursor = index };
        if (_content.View == "samples") { SelectSample(index); return; }
        if (_content.View == "alerts")
        {
            _binding = true;
            try
            {
                if (_rows.Any(r => r.Index == index)) Table.SelectedKey = index.ToString();
                else Table.ClearSelection();
            }
            finally { _binding = false; }
            return;
        }
        if (_content.View == "cursor") { Redraw(_content); return; }
        if (!Chart.Visible) return;
        Plot.Move(index);
        Tag.ToolTipText = Tag.Text = OutputText.Quantity(s[index], s.Unit, _content.Precision);
        CursorText.Text = "游标  " + Axis(s,index);
        Footnote.Text = Join($"原始记录 {s.Count} 点", _content.Origin);
        Footnote.ToolTipText = Join(CursorText.Text, Footnote.Text);
    }

    private static string Axis(MeasurementSeries s, int index) => EngineeringText.Position(s, index);

    private void Axes()
    {
        if (!Chart.Visible || _content?.Series is not { Count: > 0 } s) return;
        TopTick.Text = EngineeringText.Format(Plot.Top, s.Unit, 5);
        MiddleTick.Text = Plot.Top == Plot.Bottom ? "" : EngineeringText.Format(Plot.Top / 2 + Plot.Bottom / 2, s.Unit, 5);
        LowTick.Text = EngineeringText.Format(Plot.Bottom, s.Unit, 5);
        FirstTick.Text = Axis(s, Plot.First);
        LastTick.Text = Axis(s, Plot.Last);
    }
}
