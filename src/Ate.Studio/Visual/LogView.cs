using Ate.Visual;
using SimpleSharp.Gui.Text;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;
using SimpleSharp.TestEngine;

namespace Ate;

internal sealed class LogView : ListView<long>
{
    internal sealed record Line(long Id, string Time, string Station, string Level, string Message, Block? Step)
    {
        internal string Source => Station == "" ? "工程" : "工位 " + Station;
        internal string Detail => $"{Time}    {Source}    {Level}    " + (Step == null ? "" : $"[{Step.Id}]    ") + Message;
        internal bool Problem => Level is "错误" or "超限" or "失败";
    }

    private sealed class ResultRow(LogView owner) : Grid
    {
        internal long Id;
        protected override void OnContextMenuRequested(ContextMenuRequestEventArgs e)
        {
            if (e.Trigger == ContextMenuTrigger.Pointer) owner.SelectedKey = Id;
            base.OnContextMenuRequested(e);
        }
    }

    private sealed class ResultCell(LogView owner) : TextBlock
    {
        protected override void RenderText(RenderContext draw, TextLayout layout, Point origin)
        {
            var query = owner._query;
            for (int start = 0; query.Length > 0; start += query.Length)
            {
                start = layout.Text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase);
                if (start < 0) break;
                foreach (var line in layout.Lines)
                    foreach (var (left, right) in line.SelectionSpans(start, start + query.Length))
                        draw.FillRect(new(origin.X + left, origin.Y + line.Y, right - left, line.Height), Color.FromRgb(0xFFE493));
            }
            base.RenderText(draw, layout, origin);
        }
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
    private int _limit = 2000;
    private long _evicted;
    private bool _follow = true;
    internal IReadOnlyList<Line> Lines => _lines;

    internal Func<string?>? ChooseExportPath;
    internal Action<Line>? Locate;
    internal Action<string>? Feedback;

    public LogView(TextBox search, ComboBox station, ComboBox level, TextBlock count, Button reset)
    {
        (_search, _station, _level, _count, _reset) = (search, station, level, count, reset);
        SetStations(StationProfile.Legacy(Scripts.OperatorPlan.Default.Order));
        level.Items = new[] { "全部类型", "仅异常", "超限", "失败", "错误", "合格", "执行", "开始", "暂停", "停止", "发布", "试读", "恢复", "待复核", "记录" };
        station.SelectedIndex = level.SelectedIndex = 0;
        station.SelectionChanged += (_, _) => Filter();
        level.SelectionChanged += (_, _) => Filter();
        search.Observe(TextBox.TextProperty, _ => Filter());
        search.KeyDown += SearchKey;
        reset.Click += (_, _) => ResetFilters();
        ItemActivated += (_, _) => Activate();
        KeyDown += (_, e) =>
        {
            if (!e.IsDown || e.Handled) return;
            if (e.Key == (int)Key.C && e.Modifiers == (uint)(KeyModifiers.Ctrl | KeyModifiers.Shift)) Copy(true);
            else if (e.Modifiers != (uint)KeyModifiers.Ctrl) return;
            else if (e.Key == (int)Key.C) Copy(false);
            else if (e.Key == (int)Key.E) Export();
            else if (e.Key == (int)Key.F)
            {
                search.Context?.TryFocus(search);
                search.Select(0, search.Text.Length);
            }
            else return;
            e.Handled = true;
        };
        ItemHeight = 26;
        AlternatingRowBackground = Color.FromRgb(0xF5F8FB);
        Connect(_visible, line => line.Id, line =>
        {
            var row = new ResultRow(this) { ColumnSpec = "119,66,60,*", Margin = new(10, 0) };
            for (int i = 0; i < 4; i++)
            {
                var text = new ResultCell(this) { Wrap = false, ScrollOnOverflow = true, VerticalAlignment = Alignment.Center };
                Grid.SetColumn(text, i);
                row.Add(text);
            }
            Display(row, line);
            return row;
        }, Display);
        ContextMenu = new([
            new MenuAction("查看详情并定位步骤    Enter", Activate),
            new MenuAction("复制当前行    Ctrl+C", () => Copy(false)),
            new MenuAction("复制筛选结果    Ctrl+Shift+C", () => Copy(true)),
            new MenuAction("导出筛选结果    Ctrl+E", Export),
            new MenuSeparator(),
            new MenuAction("暂停滚动", () => _follow = false),
            new MenuAction("跟随最新", () => { _follow = true; Follow(); }),
            new MenuSeparator(),
            new MenuAction("清空输出", ClearLog)
        ]);
    }

    private Line? Current => SelectedIndex >= 0 ? _visible[SelectedIndex] : null;
    private string FilteredText() => string.Join(Environment.NewLine, _visible.Select(l => l.Detail));

    private void Activate()
    {
        if (Current is { } line) Locate?.Invoke(line);
        else Feedback?.Invoke("请先选择一条日志");
    }

    private void Copy(bool all)
    {
        var text = all ? FilteredText() : Current?.Detail;
        Feedback?.Invoke(string.IsNullOrEmpty(text) ? "没有可复制的日志" :
            TryCopyText(text) ? "日志已复制" : "无法写入剪贴板");
    }

    private void Export()
    {
        if (_visible.Count == 0) { Feedback?.Invoke("没有可导出的日志"); return; }
        var text = FilteredText();
        try
        {
            if (ChooseExportPath?.Invoke() is not { } path) return;
            ReportTemplate.WriteNew(path, System.Text.Encoding.UTF8.GetBytes(text));
            Feedback?.Invoke("已导出日志    " + path);
        }
        catch (Exception error) { Feedback?.Invoke("日志导出失败    " + error.Message); }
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
        var row = (ResultRow)view;
        row.Id = line.Id;
        var cells = row.Children;
        void Cell(int column, string text, uint color)
        {
            var label = (TextBlock)cells[column];
            label.Text = text;
            label.Foreground = Color.FromRgb(color);
            label.ToolTipText = line.Detail;
            label.InvalidateVisual();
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
        return _query == "" || Contains(line.Message) || Contains(line.Source) || Contains(line.Level) || Contains(line.Time) ||
            line.Step is { } step && (Contains(step.Id) || Contains(step.Title));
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

    internal void SetStations(string[] ids)
    {
        string[] sources = ["全部来源", ..ids.Select(id => "工位 " + id), "工程"];
        if (_station.Items?.Cast<string>().SequenceEqual(sources) == true) return;
        var current = _station.SelectedItem as string;
        _station.Items = sources;
        _station.SelectedIndex = Math.Max(0, Array.IndexOf(sources, current));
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

    private void UpdateCount()
    {
        _count.Text = $"{_visible.Count} / {_lines.Count}";
        _count.ToolTipText = $"匹配条数 / 保留条数。最多 {_limit} 条，已移除 {_evicted} 条较早日志";
    }

    internal void ClearLog()
    {
        _limit = 2000;
        _evicted = 0;
        _lines.Clear();
        _visible.Clear();
        UpdateCount();
    }

    internal void WriteFindings(NodeEvent e)
    {
        if (e.Findings.Length == 0 && e.Component?.Lines.Length is not > 0) return;
        _limit = 20000;
        string time = DateTime.Now.ToString("HH:mm:ss.fff");
        foreach (var line in e.Component?.Lines ?? [])
        {
            var text = $"{e.Block.Title}    {line.Name}    {line.Reading}    {line.Rule}".ReplaceLineEndings("  ");
            _lines.Add(new(++_id,time,e.Station,line.Verdict == TestVerdict.NotEvaluated ? "记录" : line.Status,text,e.Block));
        }
        foreach (var row in e.Findings)
        {
            var text = $"{row.Name}    {row.Reading}    {row.Rule}".ReplaceLineEndings("  ");
            _lines.Add(new(++_id, time, e.Station, row.Verdict == TestVerdict.NotEvaluated ? "记录" : row.Status, text, e.Block));
        }
        if (_lines.Count > _limit)
        {
            _evicted += _lines.Count - _limit;
            _lines.RemoveRange(0, _lines.Count - _limit);
        }
        _visible.Replace(_lines.Where(Matches));
        UpdateCount();
        Follow();
    }

    internal void Write(string level, string message, string station = "", Block? step = null)
    {
        if (_lines.Count == _limit)
        {
            _evicted++;
            if (_visible.Count > 0 && _visible[0].Id == _lines[0].Id) _visible.RemoveAt(0);
            _lines.RemoveAt(0);
        }
        var line = new Line(++_id, DateTime.Now.ToString("HH:mm:ss.fff"), station, level, message.ReplaceLineEndings("  "), step);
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
