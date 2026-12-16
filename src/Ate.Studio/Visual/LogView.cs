using System.Collections.ObjectModel;
using System.Collections.Specialized;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate;

internal sealed class LogView : ListView<long>
{
    internal sealed record Line(long Id, string Time, string Station, string Level, string Message)
    {
        internal string Source => Station == "" ? "工程" : "工位 " + Station;
        internal bool Problem => Level is "错误" or "超限" or "失败";
    }

    // Refresh the virtualized list once per query.
    private sealed class Results : ObservableCollection<Line>
    {
        internal void Replace(IEnumerable<Line> matches)
        {
            Items.Clear();
            foreach (var line in matches) Items.Add(line);
            OnPropertyChanged(new(nameof(Count)));
            OnPropertyChanged(new("Item[]"));
            OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
        }
    }

    private readonly List<Line> _lines = [];
    private readonly Results _visible = [];
    private readonly TextBox _search;
    private readonly ComboBox _station, _level;
    private readonly TextBlock _count;
    private readonly Button _reset;
    private bool _resetting;
    private string _query = "";
    private long _id;
    private bool _follow = true;
    internal IReadOnlyList<Line> Lines => _lines;

    public LogView(TextBox search, ComboBox station, ComboBox level, TextBlock count, Button reset)
    {
        (_search, _station, _level, _count, _reset) = (search, station, level, count, reset);
        station.Items = new[] { "全部来源", "工位 A", "工位 B", "工位 C", "工位 D", "工程" };
        level.Items = new[] { "全部类型", "仅异常", "超限", "失败", "错误", "合格", "执行", "开始", "暂停", "停止", "发布", "试读" };
        station.SelectedIndex = level.SelectedIndex = 0;
        station.SelectionChanged += (_, _) => Filter();
        level.SelectionChanged += (_, _) => Filter();
        search.Observe(TextBox.TextProperty, _ => Filter());
        search.KeyDown += SearchKey;
        reset.Click += (_, _) => ResetFilters();
        KeyDown += (_, e) =>
        {
            if (!e.IsDown || e.Key != (int)Key.F || e.Modifiers != (uint)KeyModifiers.Ctrl) return;
            search.Context?.TryFocus(search);
            search.Select(0, search.Text.Length);
            e.Handled = true;
        };
        ItemHeight = 26;
        AlternatingRowBackground = Color.FromRgb(0xF5F8FB);
        Connect(_visible, line => line.Id, line =>
        {
            var row = new Grid { ColumnSpec = "119,66,60,*", Margin = new(10, 0) };
            for (int i = 0; i < 4; i++)
            {
                var text = new TextBlock { Wrap = false, ScrollOnOverflow = true, VerticalAlignment = Alignment.Center };
                Grid.SetColumn(text, i);
                row.Add(text);
            }
            Display(row, line);
            return row;
        }, Display);
        ContextMenu = new([
            new MenuAction("暂停滚动", () => _follow = false),
            new MenuAction("跟随最新", () => { _follow = true; Follow(); }),
            new MenuSeparator(),
            new MenuAction("清空输出", ClearLog)
        ]);
    }

    protected override void OnArrange(Size finalSize)
    {
        bool resized = Math.Abs(finalSize.Height - ViewportHeight) > 0.1f;
        if (resized && finalSize.Height >= 22)
        {
            // Fit whole lines when following the tail, including after resizing the dock.
            float rows = Math.Max(1, MathF.Round(finalSize.Height / 26));
            ItemHeight = Math.Max(22, finalSize.Height / rows);
        }
        base.OnArrange(finalSize);
        if (resized) Follow();
    }

    private static void Display(Control view, Line line)
    {
        var cells = ((Grid)view).Children;
        void Cell(int column, string text, uint color)
        {
            var label = (TextBlock)cells[column];
            label.Text = text;
            label.Foreground = Color.FromRgb(color);
            label.ToolTipText = text;
        }
        Cell(0, line.Time, 0x52667A);
        Cell(1, line.Source, 0x354D63);
        Cell(2, line.Level, line.Problem ? 0xB3271Cu : line.Level == "合格" ? 0x006D51u : 0x075FABu);
        Cell(3, line.Message, 0x152B3E);
    }

    private bool Matches(Line line)
    {
        if (_station.SelectedIndex > 0 && line.Source != (string?)_station.SelectedItem) return false;
        if (_level.SelectedIndex == 1 && !line.Problem ||
            _level.SelectedIndex > 1 && line.Level != (string?)_level.SelectedItem) return false;
        bool Contains(string text) => text.Contains(_query, StringComparison.OrdinalIgnoreCase);
        return _query == "" || Contains(line.Message) || Contains(line.Source) || Contains(line.Level) || Contains(line.Time);
    }

    private void SearchKey(object? sender, KeyEventArgs e)
    {
        if (!e.IsDown || e.Handled) return;
        if (e.Key == (int)Key.Escape) _search.Text = "";
        else if (e.Key == (int)Key.Enter && ItemCount > 0)
        {
            bool previous = (e.Modifiers & (uint)KeyModifiers.Shift) != 0;
            int start = SelectedIndex < 0 && previous ? 0 : SelectedIndex;
            int next = (start + (previous ? -1 : 1) + ItemCount) % ItemCount;
            SelectedKey = _visible[next].Id;
            ScrollIntoView(next);
        }
        else return;
        e.Handled = true;
    }

    internal void ResetFilters()
    {
        _resetting = true;
        _search.Text = "";
        _station.SelectedIndex = _level.SelectedIndex = 0;
        _resetting = false;
        Filter();
    }

    private void Filter()
    {
        if (_resetting) return;
        _query = _search.Text.Trim();
        _reset.IsEnabled = _search.Text.Length != 0 || _station.SelectedIndex > 0 || _level.SelectedIndex > 0;
        ClearSelection();
        _visible.Replace(_lines.Where(Matches));
        UpdateCount();
        if (_follow) Follow();
        else VerticalOffset = 0;
    }

    private void UpdateCount() => _count.Text = $"{_visible.Count} / {_lines.Count}";

    internal void ClearLog()
    {
        _lines.Clear();
        _visible.Clear();
        UpdateCount();
    }

    internal void Write(string level, string message, string station = "")
    {
        if (_lines.Count == 2000)
        {
            if (_visible.Count > 0 && _visible[0].Id == _lines[0].Id) _visible.RemoveAt(0);
            _lines.RemoveAt(0);
        }
        var line = new Line(++_id, DateTime.Now.ToString("HH:mm:ss.fff"), station, level, message.ReplaceLineEndings("  "));
        _lines.Add(line);
        if (Matches(line))
        {
            _visible.Add(line);
            Follow();
        }
        UpdateCount();
    }

    private void Follow()
    {
        if (_follow && ItemCount > 0) ScrollIntoView(ItemCount - 1);
    }
}
