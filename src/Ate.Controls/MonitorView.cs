using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Properties;
using static Ate.Controls.ReadingStyle;

namespace Ate.Controls;

internal sealed record ChannelRow(string Id, string Title, string Value, string Status, Color StatusColor,
    string Samples, string AlertCount, Color AlertColor);

// The table follows the latest sample. The readout above the plot follows the review cursor.
public sealed partial class MonitorView : ContainerControl
{
    private MeasurementSeries[] _all = [], _rows = [];
    private MeasurementSeries[]? _deferred;
    private Func<MeasurementSeries[]>? _refresh;
    private bool _queued;
    private bool _autoSelect;
    private bool _binding, _onlyAlerts, _listMode, _compact;
    private static readonly StyledProperty<ChannelRow[]> RowsProperty = GuiProperty.Register<MonitorView, ChannelRow[]>(
        nameof(Rows), new(Array.Empty<ChannelRow>()));
    private ChannelRow[] Rows { get => GetValue(RowsProperty); set => SetValue(RowsProperty, value); }
    public MeasurementSeries? Selected { get; private set; }
    public int Cursor { get; private set; }
    public bool Frozen { get; private set; }
    public bool Live { get; private set; }
    public event Action? SelectionChanged;
    public event Action? CursorChanged;

    public MonitorView()
    {
        InitializeLayout();
        Plot.Seek += Seek;
        Plot.WindowChanged += UpdateWindow;
        Search.Observe(TextBox.TextProperty, _ => Bind());
        Search.KeyDown += (_, e) =>
        {
            if (e.IsDown && e.Key == (int)Key.Escape) { Search.Text = ""; e.Handled = true; }
        };
        Channels.SelectionChanged += (_, _) =>
        {
            if (_binding || (uint)Channels.SelectedIndex >= _rows.Length ||
                _rows[Channels.SelectedIndex].Key != Channels.SelectedKey) return;
            _autoSelect = false;
            Select(_rows[Channels.SelectedIndex]);
            _listMode = false;
            ArrangePanes();
        };
        Channels.Observe(BoundsProperty, e => { if (e.NewValue.Width != e.OldValue.Width) Columns(e.NewValue.Width); });
        Panes.Observe(BoundsProperty, _ => ArrangePanes());
        AttachmentChanged += window => { if (window == null) StopPlaying(); };
        Columns(580);
        Show([]);
    }

    protected override Size OnMeasure(Size available) => LayoutRoot.Measure(available);
    protected override void OnArrange(Size finalSize) => LayoutRoot.Arrange(Rect.FromSize(finalSize));

    private void ToggleAlerts()
    {
        _onlyAlerts = !_onlyAlerts;
        Alerts.Text = _onlyAlerts ? "显示全部" : "仅异常";
        Alerts.Foreground = _onlyAlerts ? Red : Ink;
        Bind();
    }

    private void ToggleList()
    {
        _listMode = !_listMode;
        ArrangePanes();
    }

    private void ArrangePanes()
    {
        var size = Panes.Bounds.Size;
        bool beside = size.Width >= 920;
        _compact = !beside && size.Height < 374;
        SwitchPane.Visible = _compact && Selected != null;
        SwitchPane.Text = _listMode ? "看趋势" : "看列表";
        Panes.ColumnSpec = beside ? "42*,58*" : "*";
        Panes.RowSpec = beside || _compact ? "*" : "3*,2*";
        Panes.ColumnSpacing = beside ? 12 : 0;
        Panes.RowSpacing = beside || _compact ? 0 : 8;
        Grid.SetColumn(Detail, beside ? 1 : 0);
        Grid.SetRow(Channels, beside || _compact ? 0 : 1);
        Grid.SetColumnSpan(Empty, beside ? 2 : 1);
        Grid.SetRowSpan(Empty, beside || _compact ? 1 : 2);
        Empty.Visible = Selected == null;
        Channels.Visible = Selected != null && (!_compact || _listMode);
        Detail.Visible = Selected != null && (!_compact || !_listMode);
        if (!Detail.Visible) StopPlaying();
    }

    private static string Total(MeasurementSeries s) => (s.Failures + s.Reviews).ToString();
    private void Columns(float width)
    {
        float w = Math.Max(365, width - 18);
        Channels.ColumnDefinitions = [
            new("name", "测项 / 通道", (w - 182) * .55f),
            new("value", "末次读数", (w - 182) * .45f),
            new("state", "末次", 68), new("count", "点数", 58), new("alert", "异常", 56)
        ];
    }

    private static ChannelRow Summary(MeasurementSeries s)
    {
        int last = s.Count - 1;
        var status = Describe(s.State(last), s.ReviewBand);
        return new(s.Key, s.Title, EngineeringText.Format(s[last], s.Unit, 7), status.Label, status.Ink,
            s.Count.ToString(), Total(s), s.HasAlert ? Red : Muted);
    }

    private void Bind(string? preferred = null, bool reset = false)
    {
        string query = Search.Text.Trim();
        bool Matches(MeasurementSeries s) => query == "" || s.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            s.Unit.Contains(query, StringComparison.OrdinalIgnoreCase) || s.Node.Contains(query, StringComparison.OrdinalIgnoreCase);
        _rows = _all.Where(s => (!_onlyAlerts || s.HasAlert) && Matches(s)).ToArray();
        CountText.Text = $"{_rows.Length} / {_all.Length} 项";
        CountText.ToolTipText = $"异常 {_all.Count(s => s.HasAlert)} 项，含超限及待复核";
        Empty.Text = _all.Length == 0 ? EmptyMessage : _onlyAlerts && query == "" ? "没有异常测项" : "没有符合条件的测项";
        _binding = true;
        try
        {
            Rows = _rows.Select(Summary).ToArray();
            // An early unjudged setup value must not pin the live view after results arrive.
            var keep = preferred ?? (reset || _autoSelect ? null : Selected?.Key);
            var chosen = _rows.FirstOrDefault(s => s.Key == keep) ??
                _rows.FirstOrDefault(s => s.HasAlert) ?? _rows.FirstOrDefault(s => s.Limits != null) ?? _rows.FirstOrDefault();
            Select(chosen);
            if (chosen != null)
            {
                Channels.SelectedKey = chosen.Key;
                // DSL repeat updates after the current property batch (e.g. clearing Search).
                Dispatcher?.TryPost(() =>
                {
                    if (IsAttached && Selected == chosen && Channels.SelectedIndex >= 0)
                        Channels.ScrollIntoView(Channels.SelectedIndex);
                });
            }
        }
        finally { _binding = false; }
        ArrangePanes();
    }

    public string EmptyMessage { get; set; } = "等待测量数据";

    public void RequestRefresh(Func<MeasurementSeries[]> snapshot)
    {
        if (!Live || Dispatcher is not { } ui) return;
        _refresh = snapshot;
        if (_queued || Frozen) return;
        _queued = true;
        _ = RefreshLater();
        async Task RefreshLater()
        {
            await Task.Delay(100).ConfigureAwait(false);
            ui.TryPost(() =>
            {
                _queued = false;
                if (IsAttached && IsEffectivelyVisible && Live && !Frozen && _refresh != null) Show(_refresh(), true);
            });
        }
    }

    public void Show(MeasurementSeries[] series, bool live = false, string? preferred = null, bool reset = false)
    {
        _refresh = null;
        if (reset)
        {
            _autoSelect = live;
            Frozen = _onlyAlerts = _listMode = false;
            Alerts.Text = "仅异常";
            Alerts.Foreground = Ink;
            _deferred = null;
            Search.Text = "";
        }
        Live = live;
        Freeze.Visible = Live || Frozen;
        Freeze.Text = Frozen ? (live ? "继续显示" : "显示结果") : "冻结显示";
        if (Frozen) { _deferred = series; return; }
        _all = series;
        if (preferred != null) _autoSelect = false;
        Bind(preferred, reset);
        if (!live) _autoSelect = false;
    }

    private void ToggleFreeze()
    {
        Frozen = !Frozen;
        if (Frozen)
        {
            Freeze.Text = "继续显示";
            return;
        }
        StopPlaying();
        Show(_deferred ?? _refresh?.Invoke() ?? _all, Live);
        _deferred = null;
    }

    private void Select(MeasurementSeries? series)
    {
        StopPlaying();
        Selected = series;
        Cursor = (series?.Count ?? 0) - 1;
        Plot.Show(series, Cursor);
        SelectionChanged?.Invoke();
        UpdateCursor();
    }
}
