using Ate.Scripts;

namespace Ate;

// One worker retains the virtual DUT state shared by all panels at a station.
// The test flow and item code are deliberately not invoked by hand controls.
internal sealed class ManualBench : IDisposable
{
    private readonly BenchReservation _reservation;
    private readonly HashSet<string> _disconnected = [];
    private readonly object _gate = new();
    private ScriptWorker? _worker;
    private bool _disposed;
    public ScriptProject Project { get; }
    public LabPlan Plan { get; }
    public string Station { get; }
    public int WorkerId => _worker?.ProcessId ?? 0;
    public bool Faulted => _worker == null;

    public ManualBench(ScriptProject project, string station, CancellationToken token)
    {
        project.CheckSize();
        Project = project;
        Station = station;
        Plan = LabPlan.Parse(project.Lab ?? throw new InvalidDataException("请先添加虚拟台架。"));
        if (Plan.Routes.Length == 0) throw new InvalidDataException("请先添加虚拟仪器。");
        if (station is not ("A" or "B" or "C" or "D")) throw new InvalidDataException("工位无效。");
        _reservation = new(Plan, [station], manual: true);
        try { Reset(token); }
        catch { Dispose(); throw; }
    }

    public void Reset(CancellationToken token)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            StopWorker();
            var driverOnly = Project with { Flow = "function* flow(){}", Items = "function evaluate(){}" };
            _worker = new(driverOnly, Station, "MANUAL-" + Station, token, null, manual: true);
            _disconnected.Clear();
        }
    }

    public bool IsDisconnected(string role) => _disconnected.Contains(role);

    public void InjectDisconnect(string role)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!Plan.Routes.Any(r => r.Role == role)) throw new InvalidDataException("未知仪器 " + role);
            _disconnected.Add(role);
        }
    }

    public WorkerReply Read(string role, string command, double argument, CancellationToken token)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var route = Plan.Routes.SingleOrDefault(r => r.Role == role) ?? throw new InvalidDataException("未知仪器 " + role);
            if (IsDisconnected(role)) throw new IOException("已模拟断线，请复位台架。");
            if (string.IsNullOrWhiteSpace(command) || command.Length > 32 || command.Any(char.IsControl) ||
                !double.IsFinite(argument)) throw new InvalidDataException("命令或参数无效。");
            var matching = Plan.Library.Where(item => item.Role == role && item.Command == command).ToList();
            if (matching.Count > 0 && !matching.Exists(item => argument >= item.Min && argument <= item.Max))
                throw new InvalidDataException("参数超出测试项允许范围。");
            var worker = _worker ?? throw new InvalidOperationException("驱动已停止，请复位台架。");
            try
            {
                token.ThrowIfCancellationRequested();
                return worker.Ask(new("read", Request: new(role, role + "." + command, argument,
                    "identity", route.Unit, 0, 0)), token);
            }
            catch { StopWorker(); throw; }
        }
    }

    private void StopWorker()
    {
        var worker = _worker;
        _worker = null;
        worker?.Dispose();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { StopWorker(); }
            finally { _reservation.Dispose(); }
        }
    }
}
