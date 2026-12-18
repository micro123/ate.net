using Ate.Remote;
using Ate.Visual;
using static Ate.Remote.Protocol;

namespace Ate.Runner;

// The engine waits only at a real stop. All releases consume the exact pause
// handle while holding the same lock that publishes it.
internal sealed class DebugSession
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, VisualBreakpoint> _points;
    private readonly HashSet<string> _watches;
    private readonly Dictionary<string, double> _values = [];
    private readonly RunPackage _package;
    private readonly CancellationTokenSource _stop = new();
    private readonly Action _changed;
    private readonly Action<NodeEvent> _measurement;
    private readonly TimeProvider _clock;
    private DebugState _state;
    private TaskCompletionSource? _resume;
    private bool _pauseNext, _stopping;
    private long _pausedAt;

    internal DebugTicket Ticket { get; }
    internal Target Target { get; }
    internal bool Finished { get; private set; }
    internal Task Pending { get; private set; } = Task.CompletedTask;
    internal DebugState State { get { lock (_gate) return _state; } }

    internal static void Check(RunPackage package, DebugPlan plan)
    {
        Require(package.Stations.Ids.Contains(plan.StationId), "UnknownStation");
        if (PackageLibrary.Restriction(package) is { } reason) throw new RemoteError(reason);
        var nodes = package.Visual!.Blocks.ToDictionary(b => b.Id);
        Require(plan.Breakpoints.Length <= 64 && plan.Watches.Length <= 32, "DebugPlanInvalid");
        var ids = new HashSet<string>();
        foreach (var point in plan.Breakpoints)
            Require(point != null && ids.Add(point.Node) && nodes.TryGetValue(point.Node, out var block) &&
                new VisualBreakpoint(point.Comparison, point.Threshold).Valid(block), "DebugPlanInvalid");
        Require(plan.Watches.Distinct().Count() == plan.Watches.Length && plan.Watches.All(id =>
            id != null && nodes.TryGetValue(id, out var block) && block.HasOutput && !block.Wave), "DebugPlanInvalid");
    }

    internal DebugSession(Target target, DebugTicket ticket, RunPackage package, DebugPlan plan,
        Action<NodeEvent> measurement, TimeProvider clock, Action changed)
    {
        Target = target;
        Ticket = ticket;
        _package = package;
        _measurement = measurement;
        _clock = clock;
        _changed = changed;
        _points = plan.Breakpoints.ToDictionary(p => p.Node, p => new VisualBreakpoint(p.Comparison, p.Threshold));
        _watches = [..plan.Watches];
        _pauseNext = plan.PauseAtEntry;
        _state = new(ticket.DebugId, ticket.Identity.Batch, null, package.PackageId, plan.StationId, "starting",
            null, false, null, false);
        package.Stations.Waiting = (_, wait) => Phase(wait ? "waiting" : "running");
    }

    private void Phase(string phase, Guid? run = null)
    {
        lock (_gate)
        {
            _state = _state with { StationRunId = run ?? _state.StationRunId,
                Phase = _stopping && phase != "archiving" ? "stopping" : phase };
        }
        _changed();
    }

    internal void Start(RunnerLedger ledger, Action<DebugSession> finished)
    {
        Pending = Task.Run(async () =>
        {
            string phase;
            string? verdict = null;
            bool templateFailed = false;
            try
            {
                var batch = await ledger.Debug(Ticket, _package, Observe, id => Phase("running", id),
                    () => Phase("archiving"), _stop.Token).ConfigureAwait(false);
                var result = batch.Results.Single();
                phase = result.State.ToString().ToLowerInvariant();
                verdict = result.Verdict.ToString();
                templateFailed = batch.TemplateFailed;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                phase = ledger.Blocked ? "interrupted" : _stop.IsCancellationRequested ? "cancelled" : "error";
            }
            lock (_gate)
            {
                _state = _state with { Phase = phase, Verdict = verdict, TemplateFailed = templateFailed, Pause = null, Lost = false };
                Finished = true;
                _resume = null;
            }
            finished(this);
            _stop.Dispose();
        });
    }

    private Task Observe(NodeEvent e, CancellationToken token)
    {
        if (!e.Before)
        {
            _measurement(e);
            if (_watches.Contains(e.Block.Id)) _values[e.Block.Id] = e.Value;
            return Task.CompletedTask;
        }
        token.ThrowIfCancellationRequested();
        Task wait;
        lock (_gate)
        {
            if (_stopping) return Task.Delay(Timeout.Infinite, token);
            if (!_pauseNext && !_state.Lost && (!_points.TryGetValue(e.Block.Id, out var point) || !point.Matches(e.Value)))
                return Task.CompletedTask;
            _pauseNext = false;
            _pausedAt = _clock.GetTimestamp();
            _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _state = _state with
            {
                Phase = "paused", StationRunId = e.Run,
                Pause = new(Guid.NewGuid(), e.Block.Id, e.Invocation, e.Value, new(_values))
            };
            wait = _resume.Task.WaitAsync(token);
        }
        _changed();
        return wait;
    }

    internal void Signal(string method, Guid? pauseId)
    {
        lock (_gate)
        {
            Require(!Finished && !_stopping && _state.Phase != "archiving", "DebugEnding");
            Require(!_state.Lost, "RenewRequired");
            if (method == "Pause")
            {
                Require(_resume == null, "AlreadyPaused");
                _pauseNext = true;
                _state = _state with { Phase = "pausing" };
                return;
            }
            Require(_resume != null && pauseId != null && _state.Pause?.PauseId == pauseId, "StalePause");
            _pauseNext = method == "Step";
            _state = _state with { Phase = "running", Pause = null };
            _resume!.TrySetResult();
            _resume = null;
        }
    }

    internal void Disconnected(bool lost)
    {
        lock (_gate)
        {
            if (Finished || _stopping) return;
            // Reattaching never changes the age of an existing pause.
            _state = _state with { Lost = lost };
            if (lost && _resume == null) _pauseNext = true;
        }
    }

    internal bool PauseExpired()
    {
        lock (_gate) return _resume != null && _clock.GetElapsedTime(_pausedAt) >= TimeSpan.FromSeconds(120);
    }

    internal void Stop()
    {
        lock (_gate)
        {
            if (Finished || _stopping || _state.Phase == "archiving") return;
            _stopping = true;
            _state = _state with { Phase = "stopping", Pause = null };
            // Only the engine's step token may cancel Observe. Completing its
            // waiter before the engine sees the stop would record a step error.
            _ = _stop.CancelAsync();
            _resume = null;
        }
    }
}
