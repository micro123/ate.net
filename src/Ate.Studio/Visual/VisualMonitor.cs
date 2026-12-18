using Ate.Controls;
using Ate.Views;
using SimpleSharp.Gui.Dsl;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed partial class VisualDesk
{
    private MonitorView? _monitor;
    internal MonitorSources? MonitorTools;
    internal MonitorInspector? MonitorInfo;
    private MeasurementBook? _liveReadings;
    private MeasurementSeries[] _latest = [];
    private TestRunResult? _latestRun;
    private ArchivedRun? _review;
    private string? _monitorCase;
    private CancellationTokenSource? _monitorLoad;
    internal Task MonitorPending = Task.CompletedTask;

    private void ResetMonitor()
    {
        _review = null;
        _monitorCase = null;
        _latestRun = null;
        _latest = [];
        _liveReadings = null;
    }

    private void LeaveMonitor()
    {
        _monitorLoad?.Cancel();
        _monitorLoad = null;
        MonitorTools?.Dispose();
        MonitorTools = null;
        MonitorInfo?.Dispose();
        MonitorInfo = null;
        _monitor = null;
        if (Page == "数值监视") return;
        _monitorCase = null;
        _review = null;
    }

    private void OpenMonitor(ArchivedRun? record = null, string? condition = null)
    {
        Page = "数值监视";
        _review = record;
        _monitorCase = condition;
        Refresh();
    }

    private void MonitorReading(NodeEvent e)
    {
        if (_liveReadings is not { } book) return;
        book.Observe(e);
        _monitor?.RequestRefresh(book.Snapshot);
    }

    private void FinishMonitor(TestRunResult? run, MeasurementSeries[]? series)
    {
        _latest = series ?? _liveReadings?.Snapshot() ?? [];
        _liveReadings = null;
        _latestRun = run;
        if (_monitor == null) return;
        _monitor.EmptyMessage = "本次没有可显示的读数，请检查运行输出";
        _monitor.Show(_latest);
        UpdateIdentity();
        if (_monitor.Frozen) UpdateDetails();
        MonitorTitle();
    }

    private void MonitorTitle()
    {
        string source = _review != null ? "归档回放" : !string.IsNullOrEmpty(_monitorCase) ? "工程记录" :
            _running ? "运行中" : _latestRun == null ? "当前工程" : _latestRun.State == TestRunState.Completed ? "最近运行" : "未完成";
        if (_review == null && _remoteReadingSource != null)
            source = (_targets?.Stale == true ? "数据已过期  " : "远程  ") + _remoteReadingSource;
        Shell.Find<DockItem>("FlowDocument").Title = $"数值监视  /  {source}";
    }

    private void UpdateIdentity()
    {
        var source = MonitorTools!;
        var run = _review?.Run ?? _latestRun;
        source.Find<Button>("History").Visible = !_running;
        source.Find<Panel>("Identity").Visible = run != null;
        if (run == null) return;
        source.Find<TextBlock>("Station").Text = $"工位 {run.StationId}";
        source.Find<TextBlock>("Serial").Text = run.DutId;
        source.Find<TextBlock>("StartTime").Text = $"{run.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}";
    }

    private void Monitor(Panel tools, ScrollViewer board, Panel props)
    {
        var record = _review;
        var run = record?.Run ?? _latestRun;
        var plan = record == null ? Project.InspectionPlan() : record.Snapshot?.InspectionPlan();
        var cases = plan?.Cases.Where(c => c.Capture != null).ToArray() ?? [];
        if (_monitorCase == null && !_running && run == null && cases.Length > 0)
            _monitorCase = cases.FirstOrDefault(c => c.Id == _caseId)?.Id ?? cases[0].Id;
        var condition = cases.FirstOrDefault(c => c.Id == _monitorCase);
        var view = _monitor = new MonitorView();
        board.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        board.Content = view;
        MonitorTitle();
        var source = MonitorTools = new MonitorSources();
        var info = MonitorInfo = new MonitorInspector();
        tools.Add(source.Root);
        props.Add(info.Root);
        var results = source.Find<Button>("Results");
        var traces = source.Find<Button>("Traces");
        var history = source.Find<Button>("History");
        var current = source.Find<Button>("Current");
        var active = condition == null ? results : traces;
        active.NormalColor = active.BorderColor = Color.FromRgb(0xDCECFB);
        active.Foreground = Color.FromRgb(0x075FAB);
        results.Click += (_, _) => Guard(() => OpenMonitor(record, ""));
        history.Click += (_, _) => Guard(() => { Page = "运行历史"; Refresh(); });
        current.Visible = record != null;
        current.Click += (_, _) => Guard(() => OpenMonitor());
        if (record != null)
        {
            source.Find<TextBlock>("Heading").Text = "只读归档";
            var project = source.Find<TextBlock>("ArchiveProject");
            var identity = PlanIdentity.Of(record.Run);
            project.Text = $"{identity.Project}  v{identity.Version}";
            project.Visible = true;
            results.Text = "归档读数";
            history.Text = "返回运行历史";
            Status = $"归档回放    {identity.Project}    {record.Run.DutId}    工位 {record.Run.StationId}";
        }
        source.Find<Panel>("Records").Visible = cases.Length > 0;
        var choice = source.Find<ComboBox>("Cases");
        if (cases.Length > 0)
        {
            choice.Items = cases.Select(c => c.Id).ToArray();
            choice.SelectedIndex = Math.Max(0, Array.FindIndex(cases, c => c == condition));
            void Load(int i) => OpenMonitor(record, cases[i].Id);
            ChangePcsSelection(choice, Load);
            traces.Click += (_, _) => Guard(() => Load(choice.SelectedIndex));
        }
        var origin = source.Find<TextBlock>("Origin");
        var clock = source.Find<TextBlock>("Clock");
        clock.Visible = origin.Visible = condition != null;
        if (condition?.Capture is { } cap)
        {
            origin.Text = $"{cap.Source}  ·  {cap.Clock}";
            clock.Text = condition.Ordinal ? "按序号排列" :
                $"{(cap.Timing == null ? "固定周期" : "原始时间戳")}  ·  {N(condition.PeriodMs)} ms";
        }
        UpdateIdentity();
        MeasurementSeries[] original = [];
        var bands = new Dictionary<string, MeasurementSeries>();
        void Band(MeasurementSeries item, LimitRange? range)
        {
            if (condition == null && record == null) original = _latest;
            var source = original.Single(s => s.Key == item.Key);
            void Commit(MeasurementSeries? replacement)
            {
                if (replacement == null) bands.Remove(item.Key);
                else bands[item.Key] = replacement;
                view.Show(original.Select(s => bands.GetValueOrDefault(s.Key, s)).ToArray());
            }
            if (range is { } limits)
                LoadMonitor(token => source.WithBand(limits, token), Commit);
            else Commit(null);
        }
        view.SelectionChanged += UpdateDetails;
        view.CursorChanged += UpdateReading;
        info.Find<Button>("Apply").Click += (_, _) => Guard(() =>
        {
            var limits = new LimitRange(Number(info.Find<TextBox>("Low")), Number(info.Find<TextBox>("High")));
            if (!limits.Valid) throw new InvalidDataException("请输入有效范围，下限不能高于上限");
            Band(view.Selected!, limits);
        });
        info.Find<Button>("Clear").Click += (_, _) => Guard(() => Band(view.Selected!, null));
        info.Find<Button>("Locate").Click += (_, _) => Guard(() => LocateStep(view.Selected!.Node));
        info.Find<Button>("TraceStep").Click += (_, _) => Guard(() =>
        {
            if (record != null && view.Selected?.Invocation(view.Cursor) is Guid invocation)
                ShowJournal(board, record, invocation);
        });
        info.Find<Button>("Export").Click += (_, _) => Guard(() =>
        {
            if (ChooseRecording?.Invoke("readings.csv") is not { } path) return;
            var selected = view.Selected!;
            var identity = record?.Run ?? (condition == null ? _latestRun : null);
            string provenance = condition?.Capture?.Source ?? identity?.Purpose.ToString() ?? "未归档";
            PcsWork("正在导出读数", token =>
            {
                selected.Export(path, identity, provenance, token);
                return Task.FromResult(path);
            }, file => Status = "已导出 " + Path.GetFileName(file));
        });

        void Show(MeasurementSeries[] series)
        {
            original = series;
            view.EmptyMessage = _running ? "正在等待第一条读数…" :
                run != null ? "该运行没有数值记录" : "按 F5 开始运行，或从运行历史回放测量数据";
            view.Show(series, _running, reset: true);
        }
        if (condition != null)
        {
            view.EmptyMessage = "正在读取工况记录…";
            view.Show([]);
            LoadMonitor(token => MeasurementBook.Channels(condition, token), Show);
        }
        else if (record != null)
        {
            view.EmptyMessage = "正在读取归档…";
            view.Show([]);
            LoadMonitor(_ => MeasurementBook.Read(record), Show);
        }
        else Show(_liveReadings?.Snapshot() ?? _latest);
    }

    private void LoadMonitor<T>(Func<CancellationToken, T> read, Action<T> display)
    {
        _monitorLoad?.Cancel();
        var task = _monitorLoad = new();
        var token = task.Token;
        MonitorPending = Task.Run(() =>
        {
            T data = default!;
            string? failure = null;
            try { data = read(token); }
            catch (Exception e) { failure = e.Message; }
            _dispatcher.TryPost(() =>
            {
                task.Dispose();
                if (_monitorLoad != task) return;
                _monitorLoad = null;
                if (failure == null) display(data);
                else
                {
                    Status = failure;
                    Log.Write("错误", failure);
                    if (_monitor is { Selected: null } view) { view.EmptyMessage = failure; view.Show([]); }
                }
            });
        });
    }

    private void UpdateDetails()
    {
        var info = MonitorInfo!;
        var selected = _monitor!.Selected;
        bool idle = !_running && !_monitor.Frozen;
        info.Find<TextBlock>("Name").Text = selected?.Title ?? "选择测项查看读数、限值和异常位置。";
        info.Find<TextBlock>("CursorValue").Visible = selected != null;
        info.Find<Button>("Locate").Visible = idle && _review == null && selected != null &&
            Project.Blocks.Any(b => b.Id == selected.Node);
        info.Find<Button>("TraceStep").Visible = _review != null && selected?.Invocation(_monitor.Cursor) != null;
        info.Find<Button>("Export").Visible = idle && selected != null;
        info.Find<Panel>("Archive").Visible = _review != null;
        info.Find<TextBlock>("RunId").Text = _review?.Run.StationRunId.ToString("N") ?? "";
        info.Find<Panel>("Criteria").Visible = selected != null && (selected.Limits != null || selected.Rule != "");
        info.Find<Panel>("ObserveBand").Visible = idle && selected != null && (selected.CanSetBand || selected.ReviewBand);
        if (selected == null) return;
        info.Find<TextBlock>("RuleTitle").Text = selected.ReviewBand ? "临时观察范围" : "当次判据";
        info.Find<TextBlock>("Rule").Text = selected.Limits is { } range
            ? $"{range.Low:G} … {range.High:G} {selected.Unit}" : selected.Rule;
        info.Find<Panel>("EditRange").Visible = selected.CanSetBand;
        info.Find<Button>("Clear").Visible = selected.ReviewBand;
        if (idle && selected.CanSetBand)
        {
            info.Find<TextBox>("Low").Text = N(selected.Min);
            info.Find<TextBox>("High").Text = N(selected.Max);
        }
    }

    private void UpdateReading()
    {
        if (_monitor?.Selected is not { } series) return;
        int p = _monitor.Cursor;
        MonitorInfo!.Find<TextBlock>("CursorValue").Text = $"第 {p+1} / {series.Count} 点\n{series[p]:G} {series.Unit}\n" +
            (series.Completed(p) is { } time ? $"{time.ToLocalTime():HH:mm:ss.fff}" : series.Axis(p));
    }
}
