using System.Text.Json;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.ScpiSimulation;

namespace Ate;

// The console serializes admission on its dispatcher. Only the engine owns hardware resources.
public sealed class LineSession : IAsyncDisposable
{
    private readonly ScpiSimulationWorkspace _workspace;
    private readonly CompiledTestPlan _plan;
    private readonly string _directory;
    private readonly bool _engineer;
    private readonly Guid _campaign = Guid.NewGuid();
    private readonly Dictionary<string, TestRun> _running = [];
    private readonly Dictionary<string, (string Station, Guid? Group)> _admitted = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _journal = new();

    private LineSession(ScpiSimulationWorkspace workspace, string directory, Release release, bool engineer)
    {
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
            await workspace.ConnectAsync();
            session.Log("Open");
            return session;
        }
        catch { await workspace.DisposeAsync(); throw; }
    }

    private void Log(string action, string? station = null, string? serial = null, Guid? run = null)
    {
        var entry = new { Utc = DateTimeOffset.UtcNow, Role = _engineer ? "Engineer" : "Operator",
            Action = action, Station = station, Serial = serial, Run = run, Plan = _plan.ContentId };
        lock (_journal)
            File.AppendAllText(Path.Combine(_directory, "actions.jsonl"), JsonSerializer.Serialize(entry) + "\n");
    }

    private void Validate(string station, string serial, bool retest)
    {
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
        if (_running.TryGetValue(station, out var run) && run.Completion.IsCompleted) _running.Remove(station);
    }

    public void Cancel(string station)
    {
        if (!_running.TryGetValue(station, out var ticket)) return;
        ticket.Cancel();
        Log("Cancel", station, ticket.DutId, ticket.Id);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var ticket in _running.Values) ticket.Cancel();
        await _workspace.DisposeAsync().ConfigureAwait(false);
        Log("Close");
    }
}
