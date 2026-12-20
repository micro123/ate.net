using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed record ReviewRow(int Id, string Serial, string Station, string Time, string State, string Verdict,
    string Purpose, RunSummary Summary)
{
    public SimpleSharp.Gui.Color VerdictInk => Verdict switch
    {
        "Pass" => StudioUi.Good,
        "Fail" or "Error" => StudioUi.Danger,
        _ => StudioUi.Muted
    };
}

public sealed partial class ConsoleViewModel
{
    private readonly CancellationTokenSource _reviewStop = new();
    private Task _reviewWork = Task.CompletedTask;
    private ArchivedRun? _reviewRun;
    private string? _reviewStorage;
    private RunIndex _reviewIndex = new([], 0);
    internal string RunnerStorage { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Ate.Net", "Runner", "Simulation");
    public ReviewRow[] ReviewRows { get; private set; } = [];
    public bool HasReviewRows => ReviewRows.Length != 0;
    public bool ReviewLoaded => _reviewRun != null;
    [Observable] private int _reviewId;
    [Observable] private string _reviewSource = "Studio";
    [Observable] private string _reviewFilter = "";
    [Observable] private string _reviewSummary = "选择本机数据源并查询记录。";
    [Observable] private string _reviewDetails = "";
    [Observable] private bool _reviewBusy;
    [Observable] private int _reviewTab;
    [Observable] private string _reviewIdentity = "未载入记录";

    [Command] private void ShowReview()
    {
        DockRequested?.Invoke("@review");
        if (_reviewStorage == null) QueryRuns();
    }

    [Command] private void SwitchReview()
    {
        if (ReviewBusy) return;
        ReviewSource = ReviewSource == "Studio" ? "Runner" : "Studio";
        QueryRuns();
    }

    private void ReviewOperation<T>(Func<Task<T>> work, Action<T> accept, Action<string>? failed = null)
    {
        if (ReviewBusy) return;
        ReviewBusy = true;
        ReviewSummary = "正在读取仿真历史…";
        _reviewWork = Task.Run(async () =>
        {
            T value = default!;
            string? error = null;
            try { value = await work(); }
            catch (Exception e) { error = e.Message; }
            _dispatcher.TryPost(() =>
            {
                ReviewBusy = false;
                if (error != null) { ReviewSummary = ScriptStatus = error; failed?.Invoke(error); return; }
                try { accept(value); }
                catch (Exception e) { ReviewSummary = ScriptStatus = e.Message; }
            });
        });
    }

    [Command] private void QueryRuns()
    {
        if (ReviewBusy) return;
        string storage = ReviewSource == "Studio" ? _storage : RunnerStorage;
        string filter = ReviewFilter;
        _reviewStorage = null;
        _reviewIndex = new([], 0);
        ReviewRows = [];
        OnPropertyChanged(nameof(ReviewRows));
        OnPropertyChanged(nameof(HasReviewRows));
        ReviewId = 0;
        ResetReview();
        ReviewOperation(() => new RunArchive(storage).SearchAsync(filter), index =>
        {
            _reviewStorage = storage;
            _reviewIndex = index;
            ReviewRows = index.Rows.Take(1000).Select((r, i) =>
                new ReviewRow(i + 1, r.Serial, r.Station, r.Start.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                    r.State.ToString(), r.Verdict.ToString(), r.Purpose.ToString(), r)).ToArray();
            OnPropertyChanged(nameof(ReviewRows));
            OnPropertyChanged(nameof(HasReviewRows));
            ReviewId = Math.Min(1, ReviewRows.Length);
            ReviewSummary = $"{ReviewSource}    显示 {ReviewRows.Length} / {index.Rows.Length} 条    ·    处理中 {index.Processing}    不可用批次 {index.Unavailable}";
        });
    }

    private void ResetReview()
    {
        _reviewRun = null;
        OnPropertyChanged(nameof(ReviewLoaded));
        _reviewKey = null;
        BuildPreview();
        ResetQuality();
        ReviewDetails = "";
        ReviewIdentity = "未载入记录";
        SetTraces([]);
    }

    [Command] private void LoadReview()
    {
        if (ReviewBusy || _reviewStorage is not { } storage) return;
        var row = ReviewRows.ElementAtOrDefault(ReviewId - 1);
        if (row == null) { ReviewSummary = "请先选中一条历史记录。"; return; }
        ResetReview();
        ReviewOperation(() => new RunArchive(storage).ReadAsync(row.Summary.Key), record =>
        {
            _reviewRun = record;
            OnPropertyChanged(nameof(ReviewLoaded));
            _reviewKey = row.Summary.Key;
            BuildPreview();
            var run = record.Run;
            ReviewIdentity = $"{run.DutId}    /    {run.StationId}    /    {run.Inputs.GetValueOrDefault("project")?.Text} v{run.PlanVersion}    /    {run.Verdict}";
            ReviewDetails = $"批次 {row.Summary.Key.Batch:N}    运行 {row.Summary.Key.Run:N}\n" +
                string.Join("\n", run.PlanId is "script-bench" or Visual.VisualRun.PlanId ? Scripts.ScriptBench.Describe(run) : Metric.Describe(run).Concat(run.Errors));
            ReviewSummary = $"{record.Evidence}    /    报告{(record.ReportVerified ? "已核验" : "未核验")}    /    {record.Traces.Length} 路波形";
            if (record.IntegrityVerified) SetTraces(record.Traces);
            else ReviewSummary += "    证据不完整，未载入波形";
        });
    }

    [Command] private void ViewSignals() => ReviewTab = 1;
}
