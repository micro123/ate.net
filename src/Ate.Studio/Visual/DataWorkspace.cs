using Ate.Controls;
using Ate.DataFiles;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

public sealed partial class VisualDesk
{
    internal Func<string[]>? ChooseData;
    internal Func<string,string,string?>? SaveData;
    internal Task DataPending = Task.CompletedTask;
    internal MonitorView? AnalysisView;
    private CancellationTokenSource? _analysis;
    private readonly List<string> _files = [];
    private DataAnalysis? _baseline;
    private string? _baseFile;
    private string _beforeAnalysis = "";

    internal void CloseData()
    {
        if (_share is { Snapshot:null }) StopSharing();
        _analysis?.Cancel();
        _analysis = null;
        _files.Clear();
        _baseline = null;
        _baseFile = null;
        AnalysisView = null;
        if (ViewClosed) return;
        var area = Shell.Find<Border>("DataWorkspace");
        if (area.Visible) Status = _beforeAnalysis;
        area.Visible = false;
        area.Child = null;
    }

    // This surface does not enter Guard/Refresh, which would commit or discard a pending editor.
    internal void OpenData()
    {
        try
        {
            if (Shell.Find<Border>("Collaboration").Visible) return;
            if (Shell.Find<Border>("StationSettings").Visible || Shell.Find<Border>("RemotePage").Visible) return;
            if (ChooseData?.Invoke() is not { Length: > 0 } paths) return;
            int start = _files.Count;
            foreach (var path in paths)
                if (!_files.Contains(path)) _files.Add(path);
            if (!Shell.Find<Border>("DataWorkspace").Visible) _beforeAnalysis = Status;
            Analyze(Math.Min(start, _files.Count-1));
        }
        catch (Exception e) { Status = e.Message; }
    }

    private void Analyze(int fileIndex, int stationIndex = 0, int seriesIndex = -1, int logPage = -1,
        string filter = "", bool alerts = false, Guid? locate = null, int valuesPage = -1, bool combined = false)
    {
        if (_share is { Snapshot:null }) StopSharing();
        _analysis?.Cancel();
        var job = _analysis = new();
        var token = job.Token;
        string path = _files[fileIndex];
        var area = Shell.Find<Border>("DataWorkspace");
        area.Visible = true;
        var left = new Panel { Spacing = 5, Padding = new(10) };
        var right = new Panel { Spacing = 6, Padding = new(12) };
        var grid = new Grid { ColumnSpec = "228,*,272" };
        var details = new ScrollViewer { Content = right, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetColumn(details, 2);
        grid.Add(new ScrollViewer { Content = left, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, details);
        area.Child = grid;
        AnalysisView = null;
        left.Add(Section("数据分析  ·  只读"), Row("返回工程", CloseData), Row("添加对比文件…", OpenData));
        for (int i = 0; i < _files.Count; i++)
        {
            int choice = i;
            var button = Row($"{i+1}    {Path.GetFileName(_files[i])}", () => Analyze(choice), choice == fileIndex);
            button.ToolTipText = _files[i];
            left.Add(button);
        }
        left.Add(Row("移除此文件", () =>
        {
            if (_baseFile == path) { _baseline = null; _baseFile = null; }
            _files.RemoveAt(fileIndex);
            if (_files.Count == 0) CloseData(); else Analyze(0);
        }));
        Status = "正在校验文件目录…";
        void Center(Control content)
        {
            Grid.SetColumn(content,1);
            grid.Add(content);
        }
        void ShowPoints(MeasurementSeries[] series, DataAnalysis? analysis)
        {
            var view = AnalysisView = new MonitorView();
            Center(view);
            var readout = Hint("");
            var span = Hint("");
            int first = 0, last = 0;
            void Describe()
            {
                if (view.Selected is not { } points || view.Cursor < 0) return;
                int i = view.Cursor;
                string axis = analysis == null ? "" : string.Join("  ", analysis.Axes(i).Select(a => $"{a.Node} {a.Value:G7} {a.Unit}"));
                string delta = "";
                if (analysis != null && _baseline != null)
                    delta = analysis.Difference(_baseline,i) is double diff ? $"\n相对基准  {diff:G8} {points.Unit}" : "\n无唯一可比点";
                readout.Text = $"{points.Axis(i)}   {axis}\n{points[i]:G10} {points.Unit}    {points.State(i)}{delta}\n{analysis?.Call(i)?.Path}";
            }
            void Selection()
            {
                if (view.Selected is not { } p) return;
                var (a,b) = (Math.Min(first,last),Math.Max(first,last));
                var stats = DataAnalysis.Calculate(p,p.Position(a),p.Position(b),token);
                string Value(double? d) => d?.ToString("G7") ?? "—";
                span.Text = $"{p.Axis(a)}  至  {p.Axis(b)}\n有效 {stats.Valid}    缺测 {stats.Missing}    超限 {stats.Failures}\n" +
                    $"最小 {Value(stats.Low)}    最大 {Value(stats.High)}\n均值 {Value(stats.Mean)}    峰峰值 {Value(stats.Span)}\n" +
                    $"有效值 {Value(stats.Rms)}    样本标准差 {Value(stats.Deviation)}\nΔX {p.Position(b)-p.Position(a):G7}    ΔY {p[b]-p[a]:G7} {p.Unit}";
            }
            right.Add(Section("当前读数"), readout, Section("区间统计"),
                Row("将游标设为起点", () => { if (_share is { Snapshot:null }) StopSharing(); first = view.Cursor; Selection(); }),
                Row("将游标设为终点", () => { if (_share is { Snapshot:null }) StopSharing(); last = view.Cursor; Selection(); }), span);
            view.CursorChanged += Describe;
            view.SelectionChanged += () =>
            {
                first = 0;
                last = (view.Selected?.Count ?? 1)-1;
                Selection();
            };
            view.Show(series,reset:true);
            if (analysis == null) return;
            if (locate != null && Array.IndexOf(analysis.Source.Calls,locate) is int position && position >= 0)
                view.Seek(position);
            void Export(bool image)
            {
                string ext = image ? "svg" : "csv";
                if (SaveData?.Invoke("selection."+ext,ext) is not { } target) return;
                double from = analysis.Points.Position(Math.Min(first,last));
                double to = analysis.Points.Position(Math.Max(first,last));
                DataPending = Task.Run(() =>
                {
                    try
                    {
                        analysis.Export(target,from,to,image,token);
                        Post(() => Status = "已另存 " + Path.GetFileName(target));
                    }
                    catch (Exception e) { Post(() => Status = e.Message); }
                });
            }
            right.Add(Row("跨文件对比选区", () =>
            {
                if (_share is { Snapshot:null }) StopSharing();
                string[] files = [.._files];
                double from = analysis.Points.Position(Math.Min(first,last)), to = analysis.Points.Position(Math.Max(first,last));
                Status = "正在核对测项、调用与重复副本…";
                area.Child = Row("取消对比，返回读数", () => Analyze(fileIndex,stationIndex,seriesIndex));
                DataPending = Task.Run(() =>
                {
                    try
                    {
                        var results = DataComparison.Collect(files,analysis,from,to,token);
                        Post(() => ShowResults(results,0));
                    }
                    catch (Exception ex) { Post(() => Status = ex.Message); }
                });
                void ShowResults(ComparisonRow[] results,int page)
                {
                    var table = new Panel { Padding = new(16), Spacing = 5 };
                    var included = results.Where(r => r.Status == "").ToArray();
                    Status = $"运行 {included.Select(r => r.Run!.Key).Distinct().Count()}    有效点 {included.Sum(r => (long)r.Stats!.Valid)}    排除 {results.Length-included.Length}";
                    table.Add(Section($"{analysis.Source.Title}    {analysis.Points.Axis(Math.Min(first,last))} 至 {analysis.Points.Axis(Math.Max(first,last))}    {analysis.Source.Unit}"),
                        Hint(Status + "    按运行分列，选择一行查看原数据"), Row("返回读数", () => Analyze(fileIndex,stationIndex,seriesIndex)));
                    if (page > 0) table.Add(Row("上一页",() => ShowResults(results,page-1)));
                    if ((page+1)*100 < results.Length) table.Add(Row("下一页",() => ShowResults(results,page+1)));
                    foreach (var r in results.Skip(page*100).Take(100))
                    {
                        var stats = r.Stats;
                        string label = $"{Path.GetFileName(files[r.File])}    {r.Run?.Station}    {r.Run?.Serial}    {r.Run?.Verdict}    ";
                        label += r.Status != "" ? r.Status :
                            $"有效 {stats!.Valid}    超限 {stats.Failures}    最小 {stats.Low:G7}    均值 {stats.Mean:G7}    最大 {stats.High:G7}";
                        table.Add(Row(label, () => Analyze(r.File,Math.Max(0,r.Station),r.Series)));
                    }
                    area.Child = new ScrollViewer { Content=table };
                }
            }), Row("共享选区…", () => ShowCollaboration(analysis, analysis.Points.Position(Math.Min(first,last)),
                analysis.Points.Position(Math.Max(first,last)))), Row("设为对比基准", () =>
            {
                _baseline = analysis;
                _baseFile = path;
                Analyze(fileIndex,stationIndex,seriesIndex);
            }), Row("定位调用日志", () =>
            {
                if (analysis.Call(view.Cursor) is { } call) Analyze(fileIndex,stationIndex,seriesIndex,0,call.Id.ToString("N"));
            }), Row("导出选区 CSV…", () => Export(false)), Row("另存选区图像…", () => Export(true)));
            if (_baseline != null)
            {
                right.Add(Hint($"基准    {_baseline.Station.Summary.Serial}   {_baseline.Source.Title}"),
                    Row("清除基准", () => { _baseline = null; _baseFile = null; Analyze(fileIndex,stationIndex,seriesIndex); }));
            }
        }
        void Post(Action render) => _dispatcher.TryPost(() =>
        {
            if (ViewClosed || _analysis != job || token.IsCancellationRequested) return;
            try { render(); }
            catch (Exception error) { Status = error.Message; }
        });
        DataPending = Task.Run(() =>
        {
            try
            {
                using var stream = File.OpenRead(path);
                if (stream.ReadByte() != 'P' || stream.ReadByte() != 'K')
                {
                    var legacy = LegacyData.Read(path, token);
                    Post(() =>
                    {
                        Status = "独立导入，原归档未核验。 " + legacy.Description;
                        left.Add(Hint(Status));
                        if (legacy.Series.Length > 0 && logPage < 0)
                        {
                            if (legacy.Rows.Length > 0) left.Add(Row("报告明细", () => Analyze(fileIndex,logPage:0)));
                            ShowPoints(legacy.Series,null);
                        }
                        else
                        {
                            var panel = new Panel { Spacing = 4 };
                            int page = Math.Max(logPage,0);
                            foreach (var row in legacy.Rows.Skip(page*200).Take(200))
                                panel.Add(Hint($"{row.Path}   {row.Port}   {row.Value} {row.Unit}   {row.State}  {row.Verdict}"));
                            if (page > 0) left.Add(Row("上一页",() => Analyze(fileIndex,logPage:page-1)));
                            if ((page+1)*200 < legacy.Rows.Length) left.Add(Row("下一页",() => Analyze(fileIndex,logPage:page+1)));
                            Center(new ScrollViewer { Content = panel });
                        }
                    });
                    return;
                }
                using var file = new PortableData(path,token);
                var stations = file.Stations;
                var station = stations[stationIndex];
                var summary = station.Summary;
                var journal = station.Log;
                if (seriesIndex < 0) seriesIndex = Math.Max(0,Array.FindIndex(station.Series,s => s.Limits != null));
                if (station.Series.Length == 0) logPage = Math.Max(0,logPage);
                DataAnalysis? current = null;
                LogEvent[] events = [];
                PublicCell[] cells = [];
                string? problem = null;
                var slots = stations.Select((s,i) => (s.Summary.Key.Run,i)).ToDictionary(x => x.Run,x => x.i);
                var calls = station.Calls.ToDictionary(c => c.Id);
                var paths = stations.SelectMany(s => s.Calls.Select(c => (s.Summary.Key.Run,c.Id,c.Path)))
                    .ToDictionary(c => (c.Run,c.Id),c => c.Path);
                string Caption(LogEvent e) => $"{stations[slots[e.Run]].Summary.Station}  #{e.Sequence}  {e.Utc.UtcDateTime:HH:mm:ss.fff}  {e.Level}  {e.Kind}  " +
                    $"{(e.Invocation is Guid id ? paths[(e.Run,id)] : "")}  {e.State} {e.Verdict}";
                try
                {
                    if (valuesPage >= 0) cells = file.Values(station,valuesPage);
                    else if (logPage < 0) current = new(file,station,station.Series[seriesIndex],token);
                    else events = (combined ? file.Timeline(token) : file.Events(station,token)).Where(e => (!alerts || e.Abnormal) &&
                        (e.Invocation?.ToString("N") == filter || Caption(e).Contains(filter,StringComparison.OrdinalIgnoreCase)))
                        .Skip(logPage*200).Take(201).ToArray();
                }
                catch (Exception e) { problem = e.Message; }
                Post(() =>
                {
                    Status = problem ?? $"{summary.Plan!.Project}   v{summary.Plan.Version}    {summary.Start:g}   {summary.Purpose}    {summary.State}   {summary.Verdict}";
                    left.Add(Section("工位与被测件"));
                    for (int i = 0; i < stations.Length; i++)
                    {
                        int slot = i;
                        var row = stations[i].Summary;
                        left.Add(Row($"{row.Station}    {row.Serial}    {row.Verdict}", () => Analyze(fileIndex,slot), i == stationIndex));
                    }
                    left.Add(Section("测项和通道"));
                    var select = Options(left,"选择序列",station.Series.Select(s => $"{s.Title}  [{s.Unit}]").ToArray(),
                        station.Series.ElementAtOrDefault(seriesIndex)?.Title ?? "");
                    select.SelectedIndex = station.Series.Length == 0 ? -1 : seriesIndex;
                    select.SelectionChanged += (_,_) =>
                    {
                        if (select.SelectedIndex >= 0) Analyze(fileIndex,stationIndex,select.SelectedIndex);
                    };
                    left.Add(Row("查看读数", () => Analyze(fileIndex,stationIndex,seriesIndex)),
                        Row("过程日志", () => Analyze(fileIndex,stationIndex,seriesIndex,0), logPage >= 0 && !combined),
                        Row("跨站时间线", () => Analyze(fileIndex,stationIndex,seriesIndex,0,combined:true),combined));
                    if (station.PublicPages.Length > 0)
                        left.Add(Row("公开表格和字段",() => Analyze(fileIndex,stationIndex,seriesIndex,valuesPage:0),valuesPage>=0));
                    right.Add(Section("生成时的记录"), Hint($"{station.Origin}  ·  {summary.Purpose}  ·  {summary.Verdict}\n" +
                        $"证据{(summary.Complete ? "完整" : "待复核")}    报告{(station.ReportVerified ? "已核验" : "未核验")}\n" +
                        $"日志 {journal.Source}   保留 {journal.Kept}/{journal.Read}    省略异常 {journal.MissingAlerts}" +
                        (journal.ClockReversed ? "\n检测到时间回拨" : "")));
                    if (problem != null) { Center(Hint("该区域无法读取。 " + problem)); return; }
                    if (valuesPage >= 0)
                    {
                        var list = new Panel { Spacing=4 };
                        list.Add(Section($"公开字段    {valuesPage+1} / {station.PublicPages.Length}"));
                        foreach (var cell in cells)
                            list.Add(Hint($"{calls[cell.Call].Path}   {cell.Path}    {cell.Value ?? "缺测"} {cell.Unit}    {cell.Type}"));
                        void Move(int delta) => Analyze(fileIndex,stationIndex,seriesIndex,valuesPage:valuesPage+delta);
                        if (valuesPage > 0) right.Add(Row("上一页",() => Move(-1)));
                        if (valuesPage+1 < station.PublicPages.Length) right.Add(Row("下一页",() => Move(1)));
                        Center(new ScrollViewer { Content=list });
                        return;
                    }
                    if (current != null) { ShowPoints([current.Points],current); return; }
                    var query = Field(right,"搜索等级、事件、步骤或判定",filter);
                    void Logs(int page,string text,bool abnormal) => Analyze(fileIndex,stationIndex,seriesIndex,page,text,abnormal,combined:combined);
                    right.Add(Row("筛选",() => Logs(0,query.Text,alerts)), Row(alerts ? "显示全部" : "仅异常",() => Logs(0,query.Text,!alerts)));
                    if (logPage > 0) right.Add(Row("上一页",() => Logs(logPage-1,filter,alerts)));
                    if (events.Length > 200) right.Add(Row("下一页",() => Logs(logPage+1,filter,alerts)));
                    var rows = new Panel { Spacing = 2 };
                    rows.Add(Hint(combined ?
                        $"按 UTC 近似排序，不代表因果。日志不完整 {stations.Count(s => !s.Log.Complete)} 站，时间回拨 {stations.Count(s => s.Log.ClockReversed)} 站。" :
                        "按工位原序号排列，时间为 UTC，消息正文已隐去。选择调用可返回对应读数。"));
                    if (events.Length == 0) rows.Add(Hint("可见记录中未找到匹配项"));
                    foreach (var e in events.Take(200))
                        rows.Add(Row(Caption(e),() =>
                        {
                            int slot = slots[e.Run];
                            int index = e.Invocation == null ? -1 : Array.FindIndex(stations[slot].Series,s => s.Calls.Contains(e.Invocation));
                            if (index >= 0) Analyze(fileIndex,slot,index,locate:e.Invocation);
                            else Status = "该事件没有关联的测量序列";
                        }));
                    Center(new ScrollViewer { Content = rows });
                });
            }
            catch (Exception e) { Post(() => { Status = "打开失败。 " + e.Message; Center(Hint(Status)); }); }
        });
    }
}
