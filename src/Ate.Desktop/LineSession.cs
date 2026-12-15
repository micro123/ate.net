using System.Text.Json;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.ScpiSimulation;

namespace Ate;

// The console serializes admission on its dispatcher. Only the engine owns hardware resources.
public sealed class LineSession : IAsyncDisposable
{
    private ScpiSimulationWorkspace _workspace;
    private readonly Release _release;
    private int _accepted;
    private const int SegmentRuns = 64;
    private bool _failed;
    private bool _closed;
    public Task Rotation { get; private set; } = Task.CompletedTask;
    private CompiledTestPlan _plan;
    private string _directory;
    private readonly bool _engineer;
    private readonly Guid _campaign = Guid.NewGuid();
    private readonly Dictionary<string, TestRun> _running = [];
    private readonly Dictionary<string, (string Station, Guid? Group)> _admitted = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _journal = new();

    private LineSession(ScpiSimulationWorkspace workspace, string directory, Release release, bool engineer)
    {
        _release = release;
        _workspace = workspace;
        _directory = directory;
        _engineer = engineer;
        _plan = ProgramCatalog.Prepare(workspace, release);
    }

    public static async Task<LineSession> OpenAsync(string storage, Release release, bool engineer)
    {
        string directory = Path.Combine(storage, Guid.NewGuid().ToString("N"));
        var workspace = new ScpiSimulationWorkspace(directory);
        try
        {
            workspace.Rack.RequireThreeMeters = false;
            var session = new LineSession(workspace, directory, release, engineer);
            await SimulatedLoad.ConnectAsync(workspace, release);
            session.Log("Open");
            return session;
        }
        catch { await workspace.DisposeAsync(); throw; }
    }

    private void Log(string action, string? station = null, string? serial = null, Guid? run = null)
    {
        var entry = new { Session = _campaign, Utc = DateTimeOffset.UtcNow, Role = _engineer ? "Engineer" : "Operator",
            Action = action, Station = station, Serial = serial, Run = run, Plan = _plan.ContentId };
        lock (_journal)
            File.AppendAllText(Path.Combine(_directory, "actions.jsonl"), JsonSerializer.Serialize(entry) + "\n");
    }

    private void Validate(string station, string serial, bool retest)
    {
        if (_failed || _closed) throw new InvalidOperationException("存储切换失败，请结束会话后检查。");
        if (_accepted >= SegmentRuns || !Rotation.IsCompleted) throw new InvalidOperationException("等待当前工位退场后切换存储区。");
        if (station is not ("A" or "B" or "C" or "D") || _running.ContainsKey(station))
            throw new InvalidOperationException("工位不可用。");
        if (serial.Length is 0 or > 48 || serial.Any(char.IsControl) || serial.Trim() != serial)
            throw new ArgumentException("请先录入有效序列号。");
        bool used = _admitted.TryGetValue(serial, out var original);
        if (!retest && used) throw new InvalidOperationException("该序列号已接纳。请换件或显式复测。");
        if (retest && (!_engineer || !used || original.Station != station || original.Group == null))
            throw new InvalidOperationException("只能由工程人员在原工位复测本会话的独立件。");
    }

    public Task<TestRunResult> Start(string station, string serial, bool retest)
    {
        Validate(station, serial, retest);
        Guid group = retest ? _admitted[serial].Group!.Value : Guid.NewGuid();
        Log(retest ? "Retest" : "Start", station, serial);
        var ticket = _workspace.Host.Submit(station, serial, _plan, options: new(CampaignId: _campaign,
            Purpose: TestRunPurpose.Simulation, RetestGroupId: group, Report: _workspace.Configuration.ReportTemplates[0],
            ReportDirectory: Path.Combine(_directory, "reports", Guid.NewGuid().ToString("N")), ReportRequired: true));
        _accepted++;
        _running.Add(station, ticket);
        _admitted[serial] = (station, group);
        return ObserveAsync(ticket, false);
    }

    public Task<TestRunResult>[] Coordinate(string c, string d)
    {
        Validate("C", c, false);
        Validate("D", d, false);
        if (string.Equals(c, d, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("协调组序列号重复。");
        Log("Coordinate", "C+D");
        var cohort = _workspace.Host.SubmitCohort([new("C", c, _plan), new("D", d, _plan)], TimeSpan.FromSeconds(15));
        _accepted += cohort.Runs.Count;
        foreach (var run in cohort.Runs)
        {
            _admitted[run.DutId] = (run.StationId, null);
            _running.Add(run.StationId, run);
        }
        return cohort.Runs.Select(run => ObserveAsync(run, true)).ToArray();
    }

    private async Task<TestRunResult> ObserveAsync(TestRun run, bool export)
    {
        var result = await run.Completion.ConfigureAwait(false);
        if (export)
        {
            var service = new TestReportService(_workspace.Data);
            var job = await service.WriteAsync(result, Path.Combine(_directory, "reports", run.Id.ToString("N")),
                _workspace.Configuration.ReportTemplates[0]).ConfigureAwait(false);
            if (!TestReports.VerifyDelivery(job)) throw new IOException("协调组报告未确认。");
        }
        Log(result.State + "/" + result.Verdict, run.StationId, run.DutId, run.Id);
        if (_workspace.Rack.SharedOverlap) throw new InvalidOperationException("共享仪表存在冲突。");
        return result;
    }

    public void Retire(string station)
    {
        if (!_running.TryGetValue(station, out var run) || !run.Completion.IsCompleted) return;
        _running.Remove(station);
        if (_running.Count == 0 && _accepted >= SegmentRuns)
            Rotation = Task.Run(RotateAsync);
    }

    private async Task RotateAsync()
    {
        try
        {
            if (!_workspace.Rack.AllDutsOff || _workspace.Rack.SharedOverlap)
                throw new InvalidOperationException("禁止切换存在未决操作的仿真工作区。");
            Log("Seal");
            await _workspace.DisposeAsync().ConfigureAwait(false);
            _closed = true;
            string root = Path.GetDirectoryName(_directory)!;
            _directory = Path.Combine(root, Guid.NewGuid().ToString("N"));
            _workspace = new ScpiSimulationWorkspace(_directory);
            _closed = false;
            _workspace.Rack.RequireThreeMeters = false;
            _plan = ProgramCatalog.Prepare(_workspace, _release);
            await SimulatedLoad.ConnectAsync(_workspace, _release).ConfigureAwait(false);
            Log("Resume");
            _accepted = 0;
        }
        catch { _failed = true; throw; }
    }

    public void Cancel(string station)
    {
        if (!_running.TryGetValue(station, out var ticket)) return;
        ticket.Cancel();
        Log("Cancel", station, ticket.DutId, ticket.Id);
    }

    public async ValueTask DisposeAsync()
    {
        try { await Rotation.ConfigureAwait(false); }
        catch when (_failed) { /* The caller has the failed rotation task. Still release the failed segment. */ }
        if (_closed) return;
        foreach (var ticket in _running.Values) ticket.Cancel();
        await _workspace.DisposeAsync().ConfigureAwait(false);
        Log("Close");
    }
}
