using System.Collections.Concurrent;
using Ate.Outputs;
using Ate.Scripts;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Runner;

internal sealed class RunnerStation(string id, RunnerJob job)
{
    public string Id { get; } = id;
    public RunnerJob Job { get; } = job;
    private string _serial = "";
    public string Serial
    {
        get => _serial;
        set
        {
            if (!Job.CanEdit || _serial == value) return;
            _serial = value;
            Job.SerialChanged();
        }
    }
    public void Reset()
    {
        _serial = "";
        State = "等待";
        Summary = "";
    }
    public string State { get; set; } = "等待";
    public string Summary { get; set; } = "";
}

// One admission, one report directory and one confirmation sequence. A batch owns
// several station rows, an independently started item owns exactly one.
internal sealed class RunnerJob
{
    private readonly RunPackage _package;
    private readonly string _storage;
    private readonly Action<Action> _post;
    private readonly Action<RunnerJob> _changed;
    private readonly Action<StationInput[]> _validate;
    private readonly Func<bool> _localAllowed;
    internal bool CanEdit => _localAllowed() && !Running && !Finished;
    internal bool Preparing { get; private set; }
    private CancellationTokenSource? _stop;
    public RunnerStation[] Stations { get; }
    public bool Running => _stop != null;
    public bool Finished { get; private set; }
    public bool ReceiptPending { get; private set; }
    public bool NeedsCheck => Confirmed < Operation.Checks.Length;
    public int Confirmed { get; private set; }
    public string Prompt => NeedsCheck ? $"{Confirmed + 1} / {Operation.Checks.Length}    {Operation.Checks[Confirmed]}" : "";
    public string Status { get; set; } = "";
    public string Details { get; set; } = "";
    public bool CanReport { get; private set; }
    public string? LastDirectory { get; private set; }
    public Task Pending { get; private set; } = Task.CompletedTask;
    public VerdictRow[] PcsRows { get; private set; } = [];
    public Dictionary<string, MeasurementSeries[]> Readings { get; private set; } = [];
    public OutputFrame? CompletedOutputs { get; private set; }
    public string OutputError { get; private set; } = "";
    private OperatorPlan Operation => _package.Operation;
    private bool Replay => _package.Visual?.HasInspectionPlan == true;

    public RunnerJob(RunPackage package, IEnumerable<string> ids, string storage, Action<Action> post, Action<RunnerJob> changed,
        Action<StationInput[]> validate, Func<bool> localAllowed)
    {
        _package = package;
        _storage = storage;
        _post = post;
        _changed = changed;
        _validate = validate;
        _localAllowed = localAllowed;
        Stations = ids.Select(id => new RunnerStation(id, this)).ToArray();
    }

    public StationInput[] Inputs() => Stations.Select(s => new StationInput(s.Id, s.Serial)).ToArray();
    public void SerialChanged()
    {
        Preparing = true;
        if (Confirmed > 0) Status = "编号已变更，请重新确认。";
        Confirmed = 0;
        _changed(this);
    }

    public void ConfirmStep()
    {
        if (!NeedsCheck || Running || Finished) return;
        try { _validate(Inputs()); }
        catch (ArgumentException e) { Status = e.Message; return; }
        Confirmed++;
        Status = NeedsCheck ? "请继续核对准备步骤。" : "准备完成，核对编号后再启动。";
    }

    public void AcceptResults()
    {
        if (!ReceiptPending || Running || !Finished) return;
        if (LastDirectory is { } directory)
        {
            try
            {
                var data = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
                {
                    Reviewed = DateTimeOffset.UtcNow, Package = _package.Digest, Stations = Inputs()
                });
                string destination = Path.Combine(directory, "review.json");
                string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                    {
                        file.Write(data);
                        file.Flush(true);
                    }
                    File.Move(temporary, destination);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            catch (Exception e) { Status = "签收记录未保存，请检查目录。 " + e.Message; return; }
        }
        ReceiptPending = false;
        Status = "已复核，可换件或装载其他运行包。";
    }

    public void NextBatch()
    {
        if (Running || !Finished || ReceiptPending) return;
        Confirmed = 0;
        Preparing = false;
        Finished = CanReport = false;
        LastDirectory = null;
        Readings = [];
        CompletedOutputs = null;
        OutputError = "";
        PcsRows = [];
        Details = "";
        Status = Replay ? "请重新核对设备序列号与记录。" : "请录入新件编号。";
        foreach (var station in Stations) station.Reset();
    }

    public void Start(Action<NodeEvent>? reading, bool composed)
    {
        if (Running || Finished) return;
        var package = _package;
        var inputs = Inputs();
        try { _validate(inputs); }
        catch (ArgumentException e) { Status = e.Message; return; }
        if (NeedsCheck) { Status = "请先按顺序核对准备步骤。"; return; }
        var confirmed = Operation.Checks.Take(Confirmed).ToArray();
        var monitor = reading != null;
        foreach (var s in Stations)
        {
            s.State = package.Stations.Independent ? "排队中" : "运行中";
            s.Summary = Replay ? "复算记录…" : "执行仿真序列…";
        }
        Status = Replay ? "正在复算 PCS 记录…" : package.Stations.Independent ? "等待空闲执行名额…" :
            $"正在执行 {inputs.Length} 工位仿真…";
        Details = "";
        _stop = new();
        var token = _stop.Token;
        _changed(this);
        Pending = Task.Run(async () =>
        {
            bool admitted = false;
            void Admitted()
            {
                admitted = true;
                if (!package.Stations.Independent) return;
                _post(() =>
                {
                    Stations[0].State = "运行中";
                    if (!token.IsCancellationRequested) Status = "正在执行仿真…";
                    _changed(this);
                });
            }
            try
            {
                var batch = await package.RunAsync(_storage, inputs, token, result => _post(() => Display(result)), confirmed,
                    monitor ? QueueReadings(reading!) : null, Admitted);
                var measurements = new Dictionary<string, MeasurementSeries[]>();
                var pages = new List<VisualOutputs>();
                string outputError = "";
                if (monitor)
                    foreach (var r in batch.Results)
                    {
                        Trace[] waves = [];
                        if (composed || r.Steps.Any(s => s.Outputs.ContainsKey("wave")))
                        {
                            try
                            {
                                var record = await new RunArchive(_storage).ReadAsync(new(batch.Id, r.StationRunId));
                                if (record.IntegrityVerified) waves = record.Traces;
                                if (composed) pages.Add(VisualOutputs.Read(record));
                            }
                            catch (Exception e) when (composed && e is not OutOfMemoryException)
                            {
                                outputError += $"{r.StationId} 归档无法回放，请复核过程记录。 ";
                            }
                        }
                        measurements[r.StationId] = MeasurementBook.Read(r, package.Visual, waves);
                    }
                var frame = composed ? VisualOutputs.Frame(pages) : null;
                var text = string.Join("\n\n", batch.Results.Select(r => string.Join("\n", ScriptBench.Describe(r))));
                var summary = package.Visual is { } source && source.InspectionPlan() != null &&
                    batch.Results.Single() is { State: TestRunState.Completed, EvidenceComplete: true } result
                    ? PcsReport.RunSummary(source,result) : null;
                _post(() =>
                {
                    LastDirectory = batch.Directory;
                    Readings = measurements;
                    CompletedOutputs = frame;
                    OutputError = outputError;
                    CanReport = Directory.Exists(Path.Combine(batch.Directory, "reports"));
                    Details = text;
                    if (Replay && batch.Results.Single().State == TestRunState.Completed)
                        PcsRows = ScriptBench.Rows(batch.Results.Single()).OrderBy(r => r.Verdict switch
                        {
                            TestVerdict.Fail => 0, TestVerdict.Indeterminate => 1, TestVerdict.Pass => 2, _ => 3
                        }).ToArray();
                    bool review = batch.Results.Any(r => r.State != TestRunState.Completed || !r.EvidenceComplete ||
                        r.Verdict is not (TestVerdict.Pass or TestVerdict.Fail));
                    Status = batch.Results.Any(r => r.State == TestRunState.Cancelled) ? "取消完成，请复核已记录的结果。" :
                        summary != null ? summary : review ? "存在未判定、异常或未完成的记录，请复核。" :
                        $"测试结束    合格 {batch.Results.Count(r => r.Verdict == TestVerdict.Pass)}    超限 {batch.Results.Count(r => r.Verdict == TestVerdict.Fail)}";
                    Finished = true;
                    ReceiptPending = package.Operation.Review;
                });
            }
            catch (Exception e)
            {
                _post(() =>
                {
                    if (!admitted)
                    {
                        Status = token.IsCancellationRequested ? "已取消排队，未启动。" : "未启动    " + e.Message;
                        Confirmed = 0;
                    }
                    else
                    {
                        Finished = true;
                        ReceiptPending = package.Operation.Review;
                        Status = token.IsCancellationRequested ? "取消完成" : "执行异常    " + e.Message;
                    }
                    foreach (var s in Stations.Where(s => s.State is "运行中" or "排队中"))
                    {
                        s.State = admitted ? "未完成" : "未接纳";
                        s.Summary = "";
                    }
                });
            }
            finally
            {
                _post(() =>
                {
                    _stop?.Dispose();
                    _stop = null;
                    _changed(this);
                });
            }
        });
    }

    // At most one UI message per burst, even when several stations finish steps concurrently.
    private Action<NodeEvent> QueueReadings(Action<NodeEvent> reading)
    {
        var queue = new ConcurrentQueue<NodeEvent>();
        int posted = 0;
        return e =>
        {
            queue.Enqueue(e);
            if (Interlocked.Exchange(ref posted, 1) != 0) return;
            _post(() =>
            {
                Interlocked.Exchange(ref posted, 0);
                while (queue.TryDequeue(out var value)) reading(value);
            });
        };
    }

    private void Display(TestRunResult r)
    {
        string state = r.State == TestRunState.Cancelled ? "已取消" : r.State != TestRunState.Completed ? "异常" : !r.EvidenceComplete ? "待复核" :
            r.Verdict switch { TestVerdict.Pass => "合格", TestVerdict.Fail => "超限", _ => "待复核" };
        state += $"   {r.Steps.Count} 步";
        var clauses = Components.ClauseSummary.Read(r);
        var main = ScriptBench.Rows(r).FirstOrDefault();
        var summary = r.State != TestRunState.Completed ? "请查看运行明细" : main == null ? "" : $"{main.Label}    {main.Reading}";
        if (clauses.Length > 0 && r.State == TestRunState.Completed) summary = Components.ClauseSummary.Summary(clauses);
        var row = Stations.Single(s => s.Id == r.StationId);
        row.State = state;
        row.Summary = summary;
        _changed(this);
    }

    public void Stop()
    {
        if (_stop == null) return;
        Status = "正在取消，等待工位退出…";
        _stop.Cancel();
        _changed(this);
    }

    internal void Discard()
    {
        if (!CanEdit || !Preparing) return;
        foreach (var station in Stations) station.Reset();
        Confirmed = 0;
        Preparing = false;
        Status = "已放弃本次准备，请重新扫码。";
        _changed(this);
    }
}