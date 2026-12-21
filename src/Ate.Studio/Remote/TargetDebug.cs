using Ate.Remote;
using SimpleSharp.Gui.Controls;
using LeaseControl = Ate.Remote.Control;

namespace Ate.Views;

public sealed partial class RemoteWorkspace
{
    private sealed class Attempt(Target target, string? station, string packageId)
    {
        internal Target Target { get; } = target;
        internal string? Station { get; } = station;
        internal string PackageId { get; } = packageId;
        internal Guid Request { get; } = Guid.NewGuid();
        internal Lease? Grant;
        internal Guid? DebugId;
        internal Guid? Attachment;
    }

    private Attempt? _attempt;
    private Reattach? _claim;
    private Lease? _lease;
    private bool _signal;
    private Guid? _resuming;
    private DebugState? _debug;
    private DebugState? _previousDebug;
    private StatusQuery? _lastQuery;
    private CancellationTokenSource? _heart;
    private readonly Queue<Sample> _early = [];
    internal DebugState? Session => _debug;
    internal bool CanCloseOffline => Locked && Stale && !Working;

    private static bool Ending(DebugState debug) => debug.Phase is
        "completed" or "cancelled" or "timedout" or "error" or "interrupted";

    private void StartKey() => _desk.RequestDebug(false);

    internal void Start(bool step, StopPoint[] breakpoints, string[] watches)
    {
        if (Client is not { } client || !CanStart || _state is not { } snapshot ||
            _candidate == null || _station == null) { Say("请先核对目标、工位与当前工程。",true); return; }
        var id = _candidate.PackageId;
        var attempt = _attempt = new(client.Target,_station,id);
        _early.Clear();
        _debug = null;
        _previousDebug = null;
        _lastQuery = null;
        _desk.StartedRemote(_station,NameOfTarget + "   /   " + PackageName(_candidate));
        ClosePage();
        Work("正在申请控制并启动调试…", token => Authorized(client,snapshot,attempt,lease =>
            client.Call<DebugState>("StartDebug",new DebugPlan(lease.LeaseEpoch,lease.Revision,
                snapshot.StationProfileHash,id,attempt.Station!,breakpoints,watches,step),token,attempt.Request),token),
            started =>
            {
                if (!Online) { Uncertain(); return; }
                attempt.DebugId = started.DebugId;
                _lease = attempt.Grant;
                var current = _state?.Debug;
                var debug = current != null && current.DebugId == started.DebugId ? current : started;
                SelectLiveDebug(debug);
                foreach (var sample in _early)
                    if (sample.BatchId == debug.BatchId && sample.StationId == debug.StationId) _desk.Received(sample);
                _early.Clear();
                UpdateDebug(debug);
            }, FailedMutation);
    }

    private void Activate(Switch change)
    {
        if (Client is not { } client || _state is not { } snapshot || _library == null) return;
        var library = _library;
        var attempt = _attempt = new(client.Target,null,change.Package.PackageId);
        Work("正在核验并切换常规版本…",token => Authorized(client,snapshot,attempt,lease =>
            client.Call<ActivationResult>("Activate",new Activation(lease.LeaseEpoch,lease.Revision,
                snapshot.StationProfileHash,change.Package.PackageId,snapshot.Effective?.PackageId,
                library.Current?.PackageId,change.Rollback ? library.Previous?.PackageId : null),token,attempt.Request),token),
            result =>
            {
                Release();
                _desk.Log.Write("发布","常规版本已切换    " + PackageName(result.Current));
                ReloadList(result.Current.PackageId);
            }, FailedMutation);
    }

    private async Task<T> Authorized<T>(RemoteClient client, Snapshot snapshot, Attempt attempt,
        Func<Lease,Task<T>> execute, CancellationToken token)
    {
        var grant = await client.Call<Lease>("Acquire",new Acquire(snapshot.Revision,snapshot.StationProfileHash),token);
        attempt.Grant = grant;
        _dispatcher.TryPost(() =>
        {
            if (!_closed && Client == client && _attempt == attempt) Heartbeat(client,grant);
        });
        try { return await execute(grant); }
        catch (RemoteError)
        {
            // A definite rejection cannot start anything. On a lost response,
            // preserve the original request instead of guessing or retrying.
            try { await client.Call<Empty>("Release",new LeaseControl(grant.LeaseEpoch),token); }
            catch (Exception e) when (e is not OutOfMemoryException) { client.Dispose(); }
            throw;
        }
    }

    private void FailedMutation(Exception error)
    {
        if (_attempt?.Grant != null && error is not RemoteError) { Uncertain(); return; }
        var debug = Debugging;
        Release();
        if (debug) _desk.EndedRemote(null,ErrorText(error));
        if (error is RemoteError { Code:"RevisionChanged" or "StationProfileChanged" or "VersionChanged" })
        {
            SetPlan(null);
            Say("现场状态已变，请刷新计划并重新确认。",true);
        }
    }

    private void Uncertain()
    {
        _lease = null;
        _heart?.Cancel();
        if (Online) Client?.Dispose();
        Say("未收到回执，数据已过期。请连接原目标并查询原任务。",true);
    }

    private void Heartbeat(RemoteClient client, Lease lease)
    {
        _heart?.Cancel();
        _heart?.Dispose();
        var heart = _heart = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = heart.Token;
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
            try
            {
                while (await timer.WaitForNextTickAsync(token))
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(6));
                    await client.Call<Empty>("Renew",new LeaseControl(lease.LeaseEpoch),timeout.Token);
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (!token.IsCancellationRequested) _dispatcher.TryPost(() =>
                {
                    if (_closed || _heart != heart || _attempt == null || Client != client) return;
                    Uncertain();
                });
            }
        });
    }

    private void Release()
    {
        _attempt = null;
        _claim = null;
        _lease = null;
        _signal = false;
        _resuming = null;
        _heart?.Cancel();
        _heart?.Dispose();
        _heart = null;
        _early.Clear();
    }

    internal bool Supports(string command) => Client?.Welcome.Controls.Contains(command) == true;
    // The reply and the live snapshot travel independently. A reply alone
    // must not make the just-consumed pause available for a second command.
    internal bool Signalling => _signal || _resuming != null && _resuming == _debug?.Pause?.PauseId;

    internal void Signal(string method)
    {
        if (Client is not { } client || _lease == null || !CanSignal || _debug == null || Signalling && method != "Stop") return;
        if (!Supports(method)) { Say("当前 Runner 不支持此操作。",true); return; }
        var settings = Paused && method != "Stop" && Supports("DebugSettings") ? _desk.DebugSettings() : null;
        var action = new DebugAction(_lease.LeaseEpoch,_debug.DebugId,_debug.Pause?.PauseId,settings);
        _signal = true;
        _resuming = action.PauseId;
        _desk.TargetChanged();
        if (method == "Stop") Say("正在请求 Runner 停止本次调试…");
        _ = Task.Run(async () =>
        {
            Exception? issue = null;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                _ = await client.Call<DebugState>(method,action,timeout.Token);
            }
            catch (Exception error) when (error is not OutOfMemoryException) { issue = error; }
            _dispatcher.TryPost(() =>
            {
                if (_closed || Client != client || _attempt?.DebugId != action.DebugId) return;
                _signal = false;
                if (issue != null) _resuming = null;
                if (issue is RemoteError e && e.Code != "LeaseLost") Say(ErrorText(e),true);
                else if (issue != null) Uncertain();
                Draw();
            });
        });
    }

    private void UpdateDebug(DebugState next)
    {
        if (_attempt?.DebugId != next.DebugId || _debug == next) return;
        var prior = _debug;
        _debug = next;
        if (Ending(next))
        {
            _previousDebug = next;
            if (_attempt.Grant is { } grant) _lastQuery = new(_attempt.Request,grant.RecoveryId);
            Release();
            _desk.EndedRemote(next,null);
        }
        else if (next.Lost)
        {
            _lease = null;
            _heart?.Cancel();
            Say("控制已失联，请查询原任务并手动接回。",true);
        }
        else if (next.Pause != null && next.Pause.PauseId != prior?.Pause?.PauseId)
            _desk.PausedRemote(next);
        else if (next.Phase != prior?.Phase)
        {
            if (prior?.Pause != null) _desk.RunningDebug();
            _desk.Status = $"远程  {NameOfTarget}   /   工位 {next.StationId}    {StatusText.Phase(next.Phase)}";
        }
    }

    private void Recover()
    {
        if (Client is not { Connected:true } client || _attempt is not { Grant:not null } original ||
            client.Target != original.Target || Working || _lease != null) return;
        if (_claim is { } request)
        {
            var reconnect = Guid.NewGuid();
            original.Attachment = reconnect;
            Work("正在接回原调试…",async token =>
            {
                // An unanswered reattach may already own the lease. Only the
                // same connection may retrieve that exact reply after a query.
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(5));
                Lease grant;
                try { grant = await client.Call<Lease>("Reattach",request,deadline.Token,reconnect); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested && client.Connected)
                {
                    var outcome = await client.Call<Operation>("OperationStatus",
                        new StatusQuery(reconnect,request.RecoveryId),token);
                    Protocol.Require(outcome.State == "running" && outcome.DebugId == request.DebugId,"DebugEnding");
                    grant = await client.Call<Lease>("Reattach",request,token,reconnect);
                }
                await client.Call<Empty>("Renew",new LeaseControl(grant.LeaseEpoch),token);
                return (grant, snapshot:await client.Call<Snapshot>("Snapshot",new Empty(),token));
            }, result =>
            {
                if (_attempt != original) return;
                original.Attachment = null;
                _claim = null;
                _lease = result.grant;
                Heartbeat(client,result.grant);
                _debug = null;
                var session = result.snapshot.Debug;
                if (session == null || session.DebugId != original.DebugId) { Uncertain(); return; }
                UpdateDebug(session);
                if (Locked)
                {
                    ClosePage();
                    Say("已接回原调试。暂停的任务需手动继续。");
                }
            }, _ => { _claim = null; if (Online) client.Dispose(); });
            return;
        }
        Work("正在查询原任务，未重发命令…",async token =>
        {
            if (original.Attachment is { } id)
                await client.Call<Operation>("OperationStatus",new StatusQuery(id,original.Grant.RecoveryId),token);
            return await client.Call<Operation>("OperationStatus",
                new StatusQuery(original.Request,original.Grant.RecoveryId),token);
        }, operation =>
        {
            if (_attempt != original) return;
            original.Attachment = null;
            if (operation.State == "pending") { Say("目标仍在处理，请稍后再查询。"); return; }
            if (operation.State == "unknown") { ReviewNeeded(); return; }
            if (operation is { State:"running",DebugId:{ } id } && original.Station != null)
            {
                original.DebugId = id;
                if (_state?.Debug is { Phase:"archiving" or "stopping" })
                { Say("任务正在收尾，不可继续。"); return; }
                _claim = new(original.Request,id,original.Grant.RecoveryId);
                Say("已找到原任务。点击“接回调试”恢复控制，停点保持不变。");
                return;
            }
            var done = _state?.Debug;
            var station = original.Station;
            string message = "原任务    " + StatusText.Phase(operation.State);
            if (station != null && done != null && done.DebugId == operation.DebugId && Ending(done))
            {
                original.DebugId = done.DebugId;
                UpdateDebug(done);
                return;
            }
            Release();
            if (station != null) _desk.EndedRemote(null,message);
            else if (operation.State == "completed") Reload();
            Say(message);
        });
    }

    private void ReviewNeeded()
    {
        bool debug = Debugging;
        Release();
        const string message = "无法确认原任务，请在 Runner 本机复核。未重发启动或切换命令。";
        if (debug) _desk.EndedRemote(null,message);
        Say(message,true);
    }
}
