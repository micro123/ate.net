using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Mvvm;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed partial class ConsoleViewModel
{
    [Observable] private bool _historyOpen;
    [Observable] private bool _engineeringOpen;
    [Observable] private string _filter = "";
    [Observable] private string _historyHeader = "";
    [Observable] private string _historyPosition = "";
    [Observable] private string _historyText = "";
    [Observable] private bool _historyLoading;
    [Observable] private bool _archiveTrace;
    [Observable] private bool _logMode;
    [Observable] private ChartData _archiveWave = new([]);
    public bool HomeVisible => !StudioOpen && !LineOpen && !EditorOpen && !DetailsOpen && !HistoryOpen && !EngineeringOpen;
    public bool AtHome => HomeVisible && !Busy;
    public string PageTitle => StudioOpen ? "脚本工程" : LimitsOpen ? "判定项目" : LineOpen ? "连续工位" : DebugOpen ? "调试" : HistoryOpen ? "历史复核" : EngineeringOpen ? "工程设置" :
        DetailsOpen ? "结果复核" : EditorOpen ? "序列号" : "运行监控";

    private RunIndex _index = new([], 0);
    private ArchivedRun? _archived;
    private int _cursor;
    public event Action? ArchiveChanged;

    [Command] private void History()
    {
        if (!AtHome) return;
        HistoryOpen = true;
        Search();
    }

    [Command] private void LeaveHistory()
    {
        if (HistoryLoading) return;
        HistoryOpen = false;
        ArchiveWave = new([]);
        _archived = null;
        ArchiveChanged?.Invoke();
    }

    [Command] private void Search() => Load(0, true);
    [Command] private void Older() => Load(_cursor + 1, false);
    [Command] private void Newer() => Load(_cursor - 1, false);
    [Command] private void ToggleLog()
    {
        if (_archived == null) return;
        LogMode = !LogMode;
        RenderRecord(_archived);
    }

    private void Load(int cursor, bool search)
    {
        if (HistoryLoading || !HistoryOpen || (!search && (cursor < 0 || cursor >= _index.Rows.Length))) return;
        HistoryLoading = true;
        ArchiveTrace = LogMode = false;
        ArchiveWave = new([]);
        _archived = null;
        HistoryText = HistoryPosition = "";
        HistoryHeader = "正在校验历史记录…";
        ArchiveChanged?.Invoke();
        var query = Filter;
        var index = _index;
        Pending = Task.Run(async () =>
        {
            ArchivedRun? entry = null;
            string? problem = null;
            try
            {
                var archive = new RunArchive(_storage);
                if (search) index = await archive.SearchAsync(query);
                if (index.Rows.Length != 0) entry = await archive.ReadAsync(index.Rows[cursor].Key);
            }
            catch (Exception ex) { problem = ex.Message; }
            _dispatcher.TryPost(() =>
            {
                _index = index;
                _cursor = cursor;
                HistoryLoading = false;
                HistoryPosition = $"{(index.Rows.Length > 0 ? cursor + 1 : 0)} / {index.Rows.Length}    不可用 {index.Unavailable}";
                _archived = entry;
                if (entry == null) HistoryHeader = problem ?? "没有匹配记录";
                else RenderRecord(entry);
            });
        });
    }

    private void RenderRecord(ArchivedRun entry)
    {
        var r = entry.Run;
        var key = _index.Rows[_cursor].Key;
        HistoryHeader = $"{r.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}    {r.StationId}  /  {r.DutId}    {r.State}  ·  {r.Verdict}";
        var lines = new List<string>
        {
            $"批次  {key.Batch:N}",
            $"结束  {r.FinishedAt.ToLocalTime():HH:mm:ss.fff}    {r.Purpose}    {r.PlanId} v{r.PlanVersion}",
            $"运行  {key.Run:N}",
            $"复测组  {r.RetestGroupId?.ToString("N") ?? "—"}",
            $"{entry.Evidence}    报告{(entry.ReportVerified ? "已核验" : "未核验")}"
        };
        lines.InsertRange(0, r.PlanId is "script-bench" or Visual.VisualRun.PlanId ? Scripts.ScriptBench.Describe(r) : Metric.Describe(r));
        if (r.Steps.FirstOrDefault(s => s.Invocation.StepPath == "main/statistics") is { } stats &&
            stats.Inputs.TryGetValue("count", out var count) && count.Kind == TestValueKind.Number)
            lines.Add($"统计起点  {stats.Inputs.GetValueOrDefault("start")?.Number ?? 0}    点数  {count.Number}");
        foreach (var step in r.Steps.OrderByDescending(step => step.State == TestStepState.Error || step.Verdict == TestVerdict.Fail))
        {
            lines.Add($"{step.Invocation.StepPath}    {step.State}    {step.Verdict}    {step.Elapsed.TotalMilliseconds:F1} ms");
            if (step.Outputs.ContainsKey("resource")) lines.Add(Timing(step));
            lines.AddRange(step.Diagnostics);
        }
        lines.AddRange(r.Errors);
        HistoryText = string.Join(Environment.NewLine, LogMode ? entry.Events : lines);
        ArchiveTrace = !LogMode && entry.Trace != null;
        if (ArchiveTrace && entry.Trace is { } trace)
        {
            ArchiveWave = Chart(trace);
            ArchiveChanged?.Invoke();
        }
    }

    private static ChartData Chart(Trace trace) => new([new ChartSeries("voltage", trace.Unit == "V" ? "电压" : "采样",
        new SampledData(trace.Samples, step: trace.Period * 1000), trace.Unit)], "ms", new(new(trace.Source, 1), 1));
}
