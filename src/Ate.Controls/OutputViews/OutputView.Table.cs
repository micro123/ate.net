using Ate.Outputs;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

namespace Ate.Controls;

public sealed partial class OutputView
{
    private sealed record Row(string Key, string Title, OutputCell Cell, int Index = 0);
    private IDisposable? _connection;
    private Row[] _rows = [];
    public IReadOnlyList<string> Keys => _rows.Select(r => r.Key).ToArray();
    private const int PageSize = 256;
    private (string Id,float Min,float Desired)[] _columns = [];

    // Size from a bounded set of public values before filtering. A filter or sort never changes column widths.
    private static float DisplayWidth(string text)
    {
        float width = 16;
        foreach (char c in text.AsSpan(0,Math.Min(48,text.Length))) width += c > 127 ? 17 : 10;
        return Math.Min(width,320);
    }

    private void FitTable(float width)
    {
        if (_columns.Length == 0 || width <= 0) return;
        float free = Math.Max(0,width-20-_columns.Sum(c => c.Min));
        float need = _columns.Sum(c => c.Desired-c.Min);
        float extra = Math.Max(0,free-need)/_columns.Length;
        float scale = need == 0 ? 0 : Math.Min(1,free/need);
        foreach (var c in _columns)
            Table.SetColumnWidth(c.Id,MathF.Floor(c.Min+(c.Desired-c.Min)*scale+extra));
    }
    private readonly List<int> _alertsFrom = [-1];

    private void Connect(IEnumerable<Row> rows, List<DataGridColumn<Row>> columns, string? selected)
    {
        _rows = rows.ToArray();
        Table.Visible = true;
        Empty.Visible = _rows.Length == 0;
        if (Table.SortColumnId is { } id && !columns.Any(c => c.Id == id && c.CanSort))
            Table.SortBy(null, DataGridSortDirection.None);
        _connection = Table.Connect(_rows, r => r.Key, columns);
        FitTable(Table.Bounds.Width);
        if (selected != null && _rows.Any(r => r.Key == selected)) Table.SelectedKey = selected;
        else Table.ClearSelection();
        OpenItem.IsEnabled = Selected != null;
    }

    private void ShowTable(OutputCell cell, ViewContent data)
    {
        var type = cell.Type;
        List<DataGridColumn<Row>> columns = [];
        IEnumerable<Row> rows = [];
        int? digits = data.Precision;
        string Summary(OutputCell value)
        {
            var text = OutputText.Format(value, digits);
            if (value.HasValue && value.Type.Kind == OutputKind.Measurement)
                text = Join(text, OutputText.Format(value.Field("verdict")));
            return text;
        }
        static string RecordSource(OutputCell value)
        {
            if (value is not { HasValue:true, Type.Kind:OutputKind.Measurement }) return "";
            var fields = value.Value!.Fields;
            return Join(fields["source"].Text!, fields["reason"].Text!, value.Type.Limits?.Describe(value.Type.Unit) ?? "");
        }
        if (type.Kind == OutputKind.Record)
        {
            columns.Add(new("field", "字段", 160, r => r.Title, (a,b) => string.CompareOrdinal(a.Title,b.Title)));
            columns.Add(new("value", "数值与判定", 192, r => Summary(r.Cell)));
            columns.Add(new("source", "来源与依据", 310, r => RecordSource(r.Cell)));
            rows = (data.Columns ?? type.VisibleFields.Select(f => f.Key).ToArray())
                .Select(k => new Row(k, type.Field(k).Title, cell.Field(k)));
        }
        else if (type.Kind == OutputKind.List)
        {
            columns.Add(new("ordinal", "序号", 80, r => r.Key, (a,b) => a.Index.CompareTo(b.Index)));
            columns.Add(new("value", "内容", 300, r => Summary(r.Cell)));
            if (cell.HasValue) rows = cell.Value!.Items.Select((v,i) => new Row((i+1).ToString(), $"第 {i+1} 项",
                new(type.Element!, v), i));
        }
        else
        {
            var rowType = cell.Row(null).Type;
            var names = data.Columns ?? type.VisibleFields.Select(f => f.Key).ToArray();
            if (names.Length == 0 || names.Distinct().Count() != names.Length)
                throw new InvalidDataException("至少选择一列，且列不能重复");
            foreach (var key in names)
            {
                var f = type.Field(key);
                var header = f.Title + (f.Type.Unit is "" or "count" || f.Type.Trace ? "" : $" / {f.Type.Unit}");
                columns.Add(new(key, header, Math.Max(76, 30 + header.Sum(c => c > 127 ? 17 : 9)),
                    r => OutputText.Format(r.Cell.Field(key), f.Type.Unit == "count" ? null : digits, unit:false),
                    (a,b) => Compare(a.Cell.Field(key), b.Cell.Field(key))));
            }
            if (cell.HasValue) rows = cell.Value!.Items.Select(v =>
            {
                string key = v.Fields[type.RowKey!].Text!;
                return new Row(key, key, new(rowType,v));
            });
        }
        var sample = rows.Take(24).ToArray();
        _columns = columns.Select(c => (c.Id,c.Width,
            sample.Select(r => DisplayWidth(c.Display(r))).Append(c.Width).Max())).ToArray();
        Search.Visible = type.Kind == OutputKind.Table && data.OnlyKeys == null;
        if (data.OnlyKeys is { } keys) rows = rows.Where(r => keys.Contains(r.Key));
        OpenItem.Visible = true;
        if (Search.Visible && data.Filter.Trim() is { Length: > 0 } term)
            rows = rows.Where(r => columns.Any(c => c.Display(r).Contains(term, StringComparison.OrdinalIgnoreCase)));
        Connect(rows, columns, data.Selected);
        if (cell.HasValue) Empty.Text = data.Filter.Length > 0 ? "未找到匹配行" : "暂无记录";
        if (!cell.HasValue && type.Kind == OutputKind.Record) Footnote.Text = Join(Empty.Text, data.Origin);
        else
        {
            int count = type.Kind == OutputKind.Record ? _rows.Length : cell.Value?.Items.Count ?? 0;
            string total = type.Kind == OutputKind.Record ? $"{count} 项" : $"{_rows.Length} / {count} 行";
            Footnote.Text = Join(total, SelectionLabel(), data.Origin);
        }
    }

    private static int Compare(OutputCell a, OutputCell b)
    {
        if (a.Type.Kind == OutputKind.Measurement) return Compare(a.Field("value"),b.Field("value"));
        if (!a.HasValue || !b.HasValue) return a.HasValue.CompareTo(b.HasValue);
        return a.Type.Numeric ? a.Value!.Number.CompareTo(b.Value!.Number) :
            string.CompareOrdinal(OutputText.Format(a), OutputText.Format(b));
    }

    private string SelectionLabel() => Selected == null ? "选择一行，回车展开" :
        "已选 " + _rows.FirstOrDefault(r => r.Key == Selected)?.Title;

    private void Selection()
    {
        if (_content is not { } data) return;
        OpenItem.IsEnabled = Selected != null;
        if (data.View is "samples" or "alerts")
        {
            if (_rows.FirstOrDefault(r => r.Key == Selected) is { } row) CursorChanged?.Invoke(row.Index);
            return;
        }
        if (data.View is not ("table" or "record")) return;
        _content = data with { Selected = Selected };
        Footnote.ToolTipText = Footnote.Text = Join($"{_rows.Length} 行", SelectionLabel(), data.Origin);
        if (_parents.Count == 0 && data.Cell.Type.Kind == OutputKind.Table) RowChanged?.Invoke(Selected);
    }

    public void SelectRow(string? key)
    {
        if (key == null) Table.ClearSelection();
        else if (_rows.Any(r => r.Key == key)) Table.SelectedKey = key;
        else throw new InvalidDataException("行键不在当前表中");
    }

    internal void Open()
    {
        if (_content == null || _rows.FirstOrDefault(r => r.Key == Selected) is not { } row) return;
        string origin = _content.Cell.Type.Kind==OutputKind.Table ? Join("行 "+row.Key,_content.Origin) : _content.Origin;
        var next = new ViewContent(row.Title, row.Cell, Precision:_content.Precision, Origin:origin);
        _parents.Push(_content);
        Redraw(next);
        if (row.Cell.Type.Trace && row.Cell.HasValue) ChannelOpened?.Invoke(row.Cell);
    }

    internal void Back()
    {
        if (!_parents.TryPop(out var content)) return;
        if (_content?.Cell.Type.Trace == true) ChannelClosed?.Invoke();
        Redraw(content);
    }

    public void CompleteChannel(OutputCell cell, MeasurementSeries? series, string reason = "")
    {
        if (_content is { } current && ReferenceEquals(current.Cell,cell))
            Redraw(current with { Series = series, Cell = cell with { Reason = reason } });
    }

    private void Samples(MeasurementSeries s, ViewContent data, int last)
    {
        int length = last - data.First + 1;
        _page = Math.Clamp(_page, 0, (length - 1) / PageSize);
        int offset = data.First + PageSize * _page, end = Math.Min(last + 1, offset + PageSize);
        Previous.Visible = Following.Visible = length > PageSize;
        Previous.IsEnabled = _page > 0;
        Following.IsEnabled = end <= last;
        Connect(Enumerable.Range(offset,end - offset).Select(i => new Row(i.ToString(), "", data.Cell,i)),
            [new("x", s.PeriodMs == null ? "序号" : "时间", 110, r => Axis(s,r.Index)),
             new("value", "采样值 " + s.Unit, 148, r => OutputText.Number(s[r.Index], data.Precision)),
             new("state", "状态", 100, r => ReadingStyle.Describe(s.State(r.Index)).Label)],
            data.Cursor.ToString());
        Footnote.Text = Join($"{offset + 1} – {end} / {s.Count} 点", data.Origin);
    }

    private void Alerts(MeasurementSeries s, ViewContent data)
    {
        List<Row> rows = [];
        if (_page == 0) _alertsFrom.RemoveRange(1,_alertsFrom.Count - 1);
        int start = _alertsFrom[_page];
        while (rows.Count < PageSize && s.NextAlert(start) is int i && i > start)
        {
            rows.Add(new(i.ToString(),"",data.Cell,i));
            start = i;
        }
        Previous.Visible = Following.Visible = s.Failures + s.Reviews > PageSize;
        Previous.IsEnabled = _page > 0;
        Following.IsEnabled = s.NextAlert(start) > start;
        if (Following.IsEnabled && _alertsFrom.Count == _page + 1) _alertsFrom.Add(start);
        Connect(rows,
            [new("x", "序号", 80, r => Axis(s,r.Index)),
             new("value", "异常值 " + s.Unit, 110, r => OutputText.Number(s[r.Index],data.Precision)),
             new("state", "状态", 90, r => ReadingStyle.Describe(s.State(r.Index)).Label)],
            data.Cursor.ToString());
        Empty.Text = "暂无异常";
        Footnote.Text = Join($"共 {s.Failures + s.Reviews} 点", "选中异常定位游标", data.Origin);
    }

    private void ChangePage(int by)
    {
        if (_content == null) return;
        _page += by;
        Redraw(_content);
    }

    private void SelectSample(int index)
    {
        if (_content is not { } data || index < data.First || data.Last >= 0 && index > data.Last)
        {
            Table.ClearSelection();
            return;
        }
        int page = (index - data.First) / PageSize;
        if (page != _page) { _page = page; Redraw(data); }
        _binding = true;
        try { Table.SelectedKey = index.ToString(); }
        finally { _binding = false; }
    }
}
