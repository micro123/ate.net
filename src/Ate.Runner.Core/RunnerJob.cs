using System.Collections.Concurrent;
using Ate.Outputs;
using Ate.Scripts;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Runner;

// Retain only the display fields for the current workpiece. The archive owns the
// step outputs, waveforms and device evidence. Recovery uses the same projection.
internal sealed record StationResult(string Status, int Steps, TimeSpan Elapsed, StationValue[] Rows, string Diagnostic,
    string? Coverage = null)
{
    public string Caption => Coverage == null ? Status : $"部分 {Coverage} · {Status}";
}

internal readonly record struct StationValue(VerdictRow Row, string Load, string Deviation)
{
    internal static StationValue From(VerdictRow row, TestStepResult? step, bool managed)
    {
        if (step == null) return new(row, "", "");
        var values = step.Outputs;
        string load = managed && values.TryGetValue("argument", out var amps) ? EngineeringText.Format(amps.Number, "A", 7) : "";
        string difference = "";
        if (row.Verdict == TestVerdict.Fail && values.TryGetValue("low", out var low) &&
            values.TryGetValue("high", out var high))
        {
            var value = values["value"].Number;
            var unit = values["unit"].Text!;
            if (value < low.Number) difference = "低于下限 " + EngineeringText.Format(low.Number - value, unit);
            else if (value > high.Number) difference = "高于上限 " + EngineeringText.Format(value - high.Number, unit);
        }
        return new(row, load, difference);
    }
}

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
    internal void Recover(string serial) => _serial = serial;
    public void Reset()
    {
        _serial = "";
        _waiting.Clear();
        RunId = null;
        Verdict = null;
        Result = null;
        State = "等待";
        Summary = "";
    }
    private readonly HashSet<Guid> _waiting = [];
    internal void Wait(Guid invocation, bool start)
    {
        if (start) _waiting.Add(invocation); else _waiting.Remove(invocation);
    }
    public bool Waiting => _waiting.Count > 0;
    private string _state = "等待";
    public string State
    {
        get => Waiting && Job.Running ? "等待仪器" : _state;
        set => _state = value;
    }
    public string Summary { get; set; } = "";
    internal Guid? RunId { get; set; }
    internal string? Verdict { get; set; }
    internal StationResult? Result { get; set; }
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
    private readonly RunnerLedger? _ledger;
    private readonly byte[] _bytes;
    public Guid? JobId { get; private set; }
    public Guid? BatchId { get; private set; }
    public string Phase { get; private set; } = "idle";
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
    public DataFiles.SaveStatus? DataFile { get; private set; }
    public Dictionary<string, MeasurementSeries[]> Readings { get; private set; } = [];
    public OutputFrame? CompletedOutputs { get; private set; }
    public string OutputError { get; private set; } = "";
    private OperatorPlan Operation => _package.Operation;
    private TestRunPurpose _purpose = TestRunPurpose.Simulation;
    internal bool Physical => _purpose == TestRunPurpose.Diagnostic;
    private bool Replay => _package.Visual?.HasInspectionPlan == true;

    public RunnerJob(RunPackage package, IEnumerable<string> ids, string storage, Action<Action> post, Action<RunnerJob> changed,
        Action<StationInput[]> validate, Func<bool> localAllowed, RunnerLedger? ledger, byte[] bytes)
    {
        _package = package;
        _storage = storage;
        _post = post;
        _changed = changed;
        _validate = validate;
        _localAllowed = localAllowed;
        _ledger = ledger;
        _bytes = bytes;
        Stations = ids.Select(id => new RunnerStation(id, this)).ToArray();
    }

    public StationInput[] Inputs() => Stations.Select(s => new StationInput(s.Id, s.Serial)).ToArray();
    public void SerialChanged()
    {
        Preparing = true;
        Phase = "preparing";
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
        if (!ReceiptPending || Running || !Finished || LastDirectory == null) return;
        if (LastDirectory is { } directory)
        {
            try
            {
                if (BatchId is not { } id) throw new InvalidDataException("不存在有效批次。");
                if (_ledger != null) _ledger.Review(id);
                else Durable.Write(Path.Combine(directory, "review.json"),
                    ReviewReceipt.For(ExecutionIdentity.For(id, _package, _purpose, Inputs())));
            }
            catch (Exception e) { Status = "签收记录未保存，请检查目录。 " + e.Message; return; }
        }
        Phase = "next";
        ReceiptPending = false;
        Status = "已复核，可换件或装载其他运行包。";
    }

    internal void Handoff()
    {
        if (BatchId is { } batch) _ledger?.Handoff(batch);
    }

    internal void Restore(RecoveredRun record)
    {
        _purpose = record.Ticket.Identity.Purpose;
        JobId = record.Ticket.JobId;
        BatchId = record.Ticket.Identity.Batch;
        LastDirectory = Path.Combine(_storage, BatchId.Value.ToString("N"));
        CanReport = Directory.Exists(Path.Combine(LastDirectory, "reports"));
        foreach (var s in Stations)
            s.Recover(record.Ticket.Identity.Stations.Single(i => i.Id == s.Id).Serial);
        foreach (var result in record.Results) Display(result);
        if (record.Views is { } views)
        {
            Readings = views.Readings;
            CompletedOutputs = views.Frame;
            OutputError = views.Error;
        }
        if (Replay && record.Results is [{ State: TestRunState.Completed } completed]) LoadPcsRows(completed);
        Finished = true;
        Confirmed = Operation.Checks.Length;
        ReceiptPending = record.Ticket.Review && !record.Reviewed;
        Phase = ReceiptPending ? "review" : "next";
        Status = ReceiptPending ? "已恢复原批次，请复核签收。" : "已恢复原批次，请换件。";
        if (OutputError != "") Status += "  " + OutputError;
        Details = string.Join("\n\n", record.Results.Select(r => string.Join("\n", ScriptBench.Describe(r))));
    }

    public void NextBatch()
    {
        if (Running || !Finished || ReceiptPending) return;
        Handoff();
        Phase = "idle";
        JobId = BatchId = null;
        Confirmed = 0;
        Preparing = false;
        Finished = CanReport = false;
        LastDirectory = null;
        DataFile = null;
        Readings = [];
        CompletedOutputs = null;
        OutputError = "";
        PcsRows = [];
        Details = "";
        Status = Replay ? "请重新核对设备序列号与记录。" : "请录入新件编号。";
        foreach (var station in Stations) station.Reset();
    }

    public void Start(Action<NodeEvent>? reading, bool composed, Action<NodeEvent>? live, Devices.ExecutionSelection? selection = null)
    {
        if (Running || Finished) return;
        var package = _package;
        var inputs = Inputs();
        try { _validate(inputs); }
        catch (ArgumentException e) { Status = e.Message; return; }
        if (NeedsCheck) { Status = "请先按顺序核对准备步骤。"; return; }
        _purpose = selection?.Purpose ?? TestRunPurpose.Simulation;
        var mode = selection?.Local != null ? "实测" : Replay ? "复算" : "仿真";
        var confirmed = Operation.Checks.Take(Confirmed).ToArray();
        var monitor = reading != null;
        foreach (var s in Stations)
        {
            s.State = package.Stations.Independent ? "排队中" : "运行中";
            s.Summary = Replay ? "复算记录…" : $"执行{mode}序列…";
        }
        Status = Replay ? "正在复算 PCS 记录…" : package.Stations.Independent ? "等待空闲执行名额…" :
            $"正在执行 {inputs.Length} 工位{mode}…";
        Details = "";
        Phase = package.Stations.Independent ? "queued" : "admitting";
        var jobId = Guid.NewGuid();
        JobId = jobId;
        _stop = new();
        var token = _stop.Token;
        _changed(this);
        Pending = Task.Run(async () =>
        {
            bool admitted = false;
            void Admitted(Guid? id)
            {
                admitted = true;
                _post(() =>
                {
                    BatchId = id;
                    Phase = "running";
                    Stations[0].State = "运行中";
                    if (!token.IsCancellationRequested) Status = $"正在执行{mode}…";
                    _changed(this);
                });
            }
            try
            {
                void Completed(TestRunResult result) => _post(() => Display(result));
                var readings = monitor ? QueueReadings(reading!) : null;
                if (live != null) readings += live;
                var batch = _ledger == null
                    ? await package.RunSelectedAsync(_storage, inputs, token, Completed, confirmed, readings, () => Admitted(null),selection)
                    : await _ledger.Execute(jobId, package, _bytes, inputs, confirmed, token, Completed, readings,
                        id => Admitted(id), () => _post(() => { Phase = "archiving"; _changed(this); }),selection);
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
                    BatchId = batch.Id;
                    LastDirectory = batch.Directory;
                    DataFile = batch.DataFile;
                    Readings = measurements;
                    CompletedOutputs = frame;
                    OutputError = outputError;
                    CanReport = Directory.Exists(Path.Combine(batch.Directory, "reports"));
                    Details = selection is { Partial:true } ?
                        "部分运行 " + selection.Coverage + "\n" + string.Join("\n", selection.Omitted.Select(pair =>
                            "未执行 · " + package.Visual!.Blocks.Single(b => b.Id == pair.Key).Title + "    " + pair.Value)) + "\n" + text : text;
                    if (Replay && batch.Results.Single().State == TestRunState.Completed)
                        LoadPcsRows(batch.Results.Single());
                    bool review = batch.Results.Any(r => r.State != TestRunState.Completed || !r.EvidenceComplete ||
                        r.Verdict is not (TestVerdict.Pass or TestVerdict.Fail));
                    Status = batch.Results.Any(r => r.State == TestRunState.Cancelled) ? "取消完成，请复核已记录的结果。" :
                        summary != null ? summary : review ? "存在未判定、异常或未完成的记录，请复核。" :
                        $"测试结束    合格 {batch.Results.Count(r => r.Verdict == TestVerdict.Pass)}    超限 {batch.Results.Count(r => r.Verdict == TestVerdict.Fail)}";
                    if (selection is { Partial:true })
                        Status = $"部分运行 {selection.Coverage}    " + (batch.Results.All(r=>r.State == TestRunState.Completed && r.EvidenceComplete)
                            ? batch.Results.Any(r=>r.Verdict == TestVerdict.Fail) ? "已选项存在超限" : "整套未判定" : Status);
                    if (DataFile != null) Status += "  " + DataFile.Message;
                    if (batch.TemplateFailed) Status += "  模板报告失败。";
                    Finished = true;
                    ReceiptPending = package.Operation.Review;
                    Phase = ReceiptPending ? "review" : "next";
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
                        Phase = "preparing";
                        JobId = null;
                    }
                    else
                    {
                        Finished = true;
                        Phase = "interrupted";
                        ReceiptPending = false;
                        Status = (token.IsCancellationRequested ? "取消收尾异常" : "执行异常") + "，请复核。 " + e.Message;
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
        var clauses = Components.ClauseSummary.Read(r);
        bool managed = r.Inputs.ContainsKey("managedImageHash");
        var rows = ScriptBench.ResultRows(r).Select(entry => StationValue.From(entry.Row, entry.Scalar, managed))
            .OrderByDescending(value => value.Row.Verdict == TestVerdict.Fail).ToArray();
        var main = rows.FirstOrDefault().Row;
        string diagnostic = r.State == TestRunState.Completed && r.EvidenceComplete ? "" :
            r.DiagnosticDetails?.FirstOrDefault(d => !d.Handled && !string.IsNullOrWhiteSpace(d.Message))?.Message ??
            r.Errors.Concat(r.Steps.SelectMany(s => s.Diagnostics)).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "";
        var summary = r.State != TestRunState.Completed ? "请查看运行明细" : main == null ? "" : $"{main.Label}    {main.Reading}";
        if (clauses.Length > 0 && r.State == TestRunState.Completed) summary = Components.ClauseSummary.Summary(clauses);
        var coverage = r.Inputs.GetValueOrDefault("coverage")?.Text;
        int steps = coverage == null ? r.Steps.Count :
            r.Steps.Count(s => s.Outputs.ContainsKey("node") && !s.Outputs.ContainsKey("omitted"));
        var row = Stations.Single(s => s.Id == r.StationId);
        row.RunId = r.StationRunId;
        row.Verdict = r.Verdict.ToString();
        row.Result = new(state, steps, r.FinishedAt - r.StartedAt, rows, diagnostic, coverage);
        row.State = $"{row.Result.Caption}   {steps} 步";
        row.Summary = summary;
        _changed(this);
    }

    private void LoadPcsRows(TestRunResult run)
    {
        PcsRows = ScriptBench.Rows(run).OrderBy(r => r.Verdict switch
        {
            TestVerdict.Fail => 0, TestVerdict.Indeterminate => 1, TestVerdict.Pass => 2, _ => 3
        }).ToArray();
    }

    public void Stop()
    {
        if (_stop == null) return;
        Phase = "cancelling";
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
        Phase = "idle";
        Status = "已放弃本次准备，请重新扫码。";
        _changed(this);
    }
}
