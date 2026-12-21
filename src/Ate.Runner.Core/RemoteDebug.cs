using Ate.Remote;
using static Ate.Remote.Protocol;

namespace Ate.Runner;

internal sealed partial class RemoteAccess
{
    private DebugSession? _debug;
    private DebugState? _last;
    internal DebugState? ActiveDebug => _debug?.State;
    internal Task Pending => _debug?.Pending ?? Task.CompletedTask;

    private DebugState? VisibleDebug(Peer peer)
    {
        var state = _debug?.State ?? _last;
        if (state == null) return null;
        return _owner == peer && !state.Lost ? ForPeer(peer, state) : state with { Pause = null };
    }

    // Protocol 1.0 uses a strict reader. Do not send new fields even when a
    // different Studio version reconnects to an existing pause.
    private static DebugState ForPeer(Peer peer, DebugState state) =>
        peer.FlowDebug || state.Pause == null ? state : state with { Pause = state.Pause with { Location = null } };

    private void CheckDebug(Peer peer, DebugPlan plan)
    {
        RequireLease(peer, plan.LeaseEpoch);
        Require(_debug == null && !Bench.Occupied && !Bench.Blocked && !Bench.Recovering, "RunnerBusy");
        Expected(plan.ExpectedRevision, plan.ExpectedStationProfileHash);
    }

    private async Task<DebugState> StartDebug(RunnerListener listener, Peer peer, Guid id, DebugPlan plan)
    {
        var setup = await Post(listener, () =>
        {
            CheckDebug(peer, plan);
            _operations[id] = (_recovery, new("pending"));
            return Bench.Profile;
        });
        try
        {
            var image = await Task.Run(() => Library.Read(plan.PackageId, peer.Closed).Bind(setup), peer.Closed);
            DebugSession.Check(image.Package, plan);
            return await Post(listener, () =>
            {
                CheckDebug(peer, plan);
                using var admission = new Scripts.BenchReservation(image.Package.Stations, [new(plan.StationId, "")]);
                var ticket = _host.Ledger.AcceptDebug(id, image.Package, plan.StationId);
                var session = new DebugSession(listener.Target, ticket, image.Package, plan, _live.Record, _time,
                    () => _ = Bench.Invoke(() =>
                    {
                        if (_debug?.Ticket.DebugId != ticket.DebugId) return false;
                        if (_debug.State.Pause is { } pause) Audit("Paused", ticket.DebugId, pause.Node);
                        Bench.Advance();
                        Changed?.Invoke();
                        return true;
                    }));
                _debug = session;
                _last = null;
                _live.ClearStale(VisibleBatches());
                _operations[id] = (_recovery, new("running", ticket.DebugId, ticket.Identity.Batch, plan.PackageId));
                peer.DebugBatches.Add(ticket.Identity.Batch);
                session.Start(_host.Ledger, done => _ = Bench.Invoke(() => Finish(done)));
                Audit("DebugBatch", ticket.DebugId, ticket.Identity.Batch.ToString("N"));
                Bench.Advance();
                Changed?.Invoke();
                return ForPeer(peer, session.State);
            });
        }
        catch
        {
            await Post(listener, () =>
            {
                _operations[id] = (_operations[id].RecoveryId, new("rejected"));
                return true;
            });
            throw;
        }
    }

    private bool Finish(DebugSession session)
    {
        if (_debug != session) return false;
        var state = session.State;
        _debug = null;
        _last = Target == session.Target ? state : null;
        foreach (var pair in _operations.Where(p => p.Value.Operation.DebugId == state.DebugId).ToArray())
        {
            _operations[pair.Key] = (pair.Value.RecoveryId, pair.Value.Operation with { State = state.Phase });
            _expiry.Enqueue((_time.GetTimestamp(), pair.Key));
        }
        Audit("DebugFinished", state.DebugId, state.Phase);
        ReleaseOwner();
        Bench.Advance();
        Changed?.Invoke();
        return true;
    }

    private DebugState DebugAction(Peer peer, string method, DebugAction action)
    {
        RequireLease(peer, action.LeaseEpoch);
        if (_debug is not { } session || session.Ticket.DebugId != action.DebugId)
            throw new RemoteError("UnknownDebug");
        Require(peer.FlowDebug || method is not ("StepOver" or "StepOut") && action.Settings == null, "CapabilityMissing");
        Require(action.Settings == null || method is not ("Pause" or "Stop"), "DebugPlanInvalid");
        if (method == "Stop") StopDebug(action.DebugId);
        else
        {
            session.Signal(method, action.PauseId, action.Settings);
            Bench.Advance();
            Changed?.Invoke();
        }
        return ForPeer(peer, session.State);
    }

    internal void StopDebug(Guid id)
    {
        if (_debug is not { } session || session.Ticket.DebugId != id) throw new RemoteError("UnknownDebug");
        session.Stop();
        Bench.Advance();
        Audit("Stopping", id);
        Changed?.Invoke();
    }

    private Lease Reattach(Peer peer, Guid requestId, Reattach request)
    {
        Require(peer.Dynamic && peer.Queried.Contains(request.OriginalRequestId), "QueryRequired");
        Require(_operations.TryGetValue(request.OriginalRequestId, out var original) &&
            original.Operation.DebugId == request.DebugId && original.RecoveryId == request.RecoveryId, "UnknownDebug");
        if (_debug is not { } session || session.Ticket.DebugId != request.DebugId ||
            session.Finished || session.State.Phase is "stopping" or "archiving") throw new RemoteError("DebugEnding");
        Require(_recovery == request.RecoveryId && _owner == null && session.State.Lost, "Controlled");
        _owner = peer;
        _epoch++;
        peer.DebugBatches.Add(session.Ticket.Identity.Batch);
        _operations[requestId] = (_recovery, original.Operation);
        Bench.Advance();
        Changed?.Invoke();
        return new(_epoch, _recovery, Bench.Revision);
    }
}
