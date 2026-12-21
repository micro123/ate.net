using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ate.Remote;
using static Ate.Remote.Protocol;

namespace Ate.Runner;

// Called on the same dispatcher as the local controls. Byte validation and socket
// IO are kept outside, with fresh checks on re-entry before each state change.
internal sealed partial class RemoteAccess
{
    private readonly RunnerHost _host;
    private readonly TimeProvider _time;
    private RunnerBench Bench => _host.Bench;
    private PackageLibrary Library => _host.Library;
    private readonly LiveFeed _live = new();
    private readonly HashSet<Peer> _peers = [];
    private readonly string _audit;
    private readonly Lock _auditLock = new();
    private RunnerListener? _listener;
    private Ate.Remote.Discovery? _announcement;
    private long _policy;
    internal long Policy => Interlocked.Read(ref _policy);
    internal bool AllowActivate { get; private set; }
    internal bool AllowHistory { get; private set; }
    internal int Connections => _peers.Count;
    internal string? Controller => _owner?.Name;
    internal IPEndPoint? Endpoint => _listener?.Endpoint;
    internal Target? Target => _listener?.Target;
    internal event Action? Changed;
    internal string Discovery { get; private set; } = "未启用";
    internal bool AuditFailed { get; private set; }

    internal RemoteAccess(RunnerHost host, TimeProvider? clock = null)
    {
        _host = host;
        _time = clock ?? TimeProvider.System;
        _audit = Path.Combine(host.Instance.State, "remote.jsonl");
        Bench.LiveReading = _live.Record;
        Bench.Changed += () => _live.ClearStale(VisibleBatches());
    }

    internal void Audit(string action, Guid? id = null, string? result = null)
    {
        lock (_auditLock)
        {
            try
            {
                File.AppendAllText(_audit, JsonSerializer.Serialize(new
                {
                    At = _time.GetUtcNow(), _host.Instance.BootId, Action = action, Id = id, Result = result
                }) + "\n");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AuditFailed = true; }
        }
    }

    internal void Enable(string address, int port)
    {
        if (_listener != null) throw new InvalidOperationException("请先关闭原监听。");
        if (!IPAddress.TryParse(address, out var ip)) throw new ArgumentException("请指定本机网卡的 IP 地址。");
        var listener = new RunnerListener(this, _host.Instance, ip, port);
        _listener = listener;
        _live.Reset(true);
        Interlocked.Increment(ref _policy);
        listener.Start();
        Discovery = "仅支持手动连接";
        if (!IPAddress.IsLoopback(ip))
        {
            try
            {
                _announcement = Ate.Remote.Discovery.Publish(listener.Endpoint, listener.Target.ListenerId,
                    _host.Mode == "desktop" ? "desktop" : "headless", () => _ = Bench.Invoke(() =>
                    {
                        if (_listener != listener) return false;
                        _announcement?.Dispose();
                        _announcement = null;
                        Discovery = "仅支持手动连接";
                        Changed?.Invoke();
                        return true;
                    }));
                Discovery = "已发布";
            }
            catch (Exception e) when (e is not OutOfMemoryException) { Audit("DiscoveryUnavailable"); }
        }
        Audit("Enabled", listener.Target.ListenerId);
        Changed?.Invoke();
    }

    internal void SetPolicy(bool activate, bool history)
    {
        if (_listener == null) throw new InvalidOperationException("请先开启远程调试。");
        if (AllowActivate == activate && AllowHistory == history) return;
        AllowActivate = activate;
        AllowHistory = history;
        Interlocked.Increment(ref _policy);
        RevokeDownloads();
        Bench.Advance();
        foreach (var peer in _peers.Where(p => p.SubscriptionId != Guid.Empty))
        {
            peer.Send(new(Guid.Empty, null, Json(new Feed(peer.SubscriptionId, State(peer), [], true))), Policy);
            peer.SubscriptionId = Guid.Empty;
        }
        Audit("Scope", result:$"activate={activate},history={history}");
        Changed?.Invoke();
    }

    internal void Disable()
    {
        if (_listener is not { } listener) return;
        _listener = null;
        listener.Dispose();
        _announcement?.Dispose();
        _announcement = null;
        _live.Reset(false);
        _peers.Clear();
        ResetTransfers();
        _requests.Clear();
        _operations.Clear();
        _expiry.Clear();
        AllowActivate = AllowHistory = false;
        _last = null;
        if (_debug is { } session)
        {
            _owner = null;
            StopDebug(session.Ticket.DebugId);
        }
        else ReleaseOwner();
        Discovery = "未启用";
        Audit("Disabled", listener.Target.ListenerId);
        Changed?.Invoke();
    }

    internal Task<T> Post<T>(RunnerListener listener, Func<T> work) =>
        Bench.Invoke(() =>
        {
            Require(listener == _listener, "TargetChanged");
            return work();
        });

    internal Welcome Join(Peer peer, Hello hello)
    {
        Require(hello.Major == 1 && hello.Minor >= 0, "VersionMismatch");
        Require(hello.Name.Length is > 0 and <= 48 && !hello.Name.Any(char.IsControl), "InvalidName");
        Require(_peers.Count < 12, "Capacity");
        peer.Dynamic = hello.DynamicStations;
        peer.FlowDebug = peer.Dynamic && hello.Minor >= 1;
        peer.Name = hello.Name;
        _peers.Add(peer);
        Audit("Connected", peer.Id, peer.Address.ToString());
        Changed?.Invoke();
        return new(Target!, 1, peer.FlowDebug ? 1 : 0, _host.Mode == "desktop" ? "desktop" : "headless",
            OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsLinux() ? "Linux" : "Other",
            RuntimeInformation.ProcessArchitecture.ToString(), peer.Dynamic,
            ["ATE.NET/Visual/1","ATE.NET/Visual/2",RunPackage.Format],
            peer.FlowDebug ? ["StartDebug","Pause","Step","StepOver","StepOut","DebugSettings","Continue","Stop","Reattach"] :
            peer.Dynamic ? ["StartDebug","Pause","Step","Continue","Stop","Reattach"] : [],
            RunPackage.MaximumBytes, FrameLimit, State(peer));
    }

    internal void Leave(Peer peer)
    {
        _peers.Remove(peer);
        RevokeTransfers(peer);
        if (_owner == peer) LostOwner();
        Audit("Disconnected", peer.Id);
        Changed?.Invoke();
    }

    private HashSet<Guid> VisibleBatches()
    {
        var batches = Bench.Jobs.Where(j => j.BatchId.HasValue).Select(j => j.BatchId!.Value).ToHashSet();
        if ((_debug?.State ?? _last) is { } debug) batches.Add(debug.BatchId);
        return batches;
    }

    private string? Reason => _host.Ledger.Blocked || Bench.Recovering ? "RecoveryRequired" :
        Library.Damaged ? "PackageDamaged" : Library.NeedsConfirmation || Bench.BlockReason != null ? "ConfirmStations" :
        Bench.LoadFailed ? "LoadFailed" : Bench.Configuring || Bench.Occupied || _debug != null ? "RunnerBusy" :
        _owner != null || !Bench.LocalAllowed ? "Controlled" : null;

    internal Snapshot State(Peer peer, long? through = null)
    {
        var plan = Bench.Package?.Stations;
        string[] ids = plan != null ? [..plan.Ids] : Bench.Profile?.Stations ?? [];
        string[] order = plan != null ? [..plan.ScanOrder] : ids;
        var rows = ids.Select(id =>
        {
            if (plan == null) return new StationState(id, "unbound", null, null, null, false, null);
            var row = Bench[id];
            var job = row.Job;
            string phase = row.Waiting ? "waiting" : row.Verdict != null && job.Running ? "archiving" : job.Phase;
            return new StationState(id, phase, job.JobId, job.BatchId, row.RunId, job.ReceiptPending, row.Verdict);
        }).ToArray();
        return new(Bench.Revision, Bench.ProfileHash, plan == null ? Bench.Profile == null ? "empty" : "unbound" :
            Bench.Profile == null ? "default" : "configured", plan == null ? Bench.Profile?.Mode.ToString() :
            plan.Independent ? "Independent" : "Batch", plan?.MaxParallel ?? Bench.Profile?.MaxParallel ?? 0,
            ids, order, rows, Bench.Package == null ? null : PackageLibrary.Info(Bench.Package), AllowActivate,
            AllowHistory, Controller, Reason == null && peer.Dynamic, Reason, VisibleDebug(peer), through ?? _live.Cursor, Policy);
    }

    internal Subscription Subscribe(Peer peer, Subscribe request)
    {
        Require(request.Station == null || StationProfile.ValidId(request.Station), "UnknownStation");
        Require(request.After == null || request.Policy == Policy, "ScopeChanged");
        var data = _live.Read(request.Station, request.After, VisibleBatches());
        peer.SubscriptionId = Guid.NewGuid();
        peer.Filter = request.Station;
        peer.Policy = Policy;
        peer.After = data.Through;
        peer.Revision = Bench.Revision;
        return new(peer.SubscriptionId, State(peer, data.Through), data.Values, data.Gap);
    }

    internal void Tick()
    {
        CheckTime();
        ExpireTransfers();
        foreach (var peer in _peers)
        {
            if (!peer.Live || peer.SubscriptionId == Guid.Empty || peer.Policy != Policy ||
                peer.Revision == Bench.Revision && peer.After == _live.Cursor) continue;
            var data = _live.Read(peer.Filter, peer.After, VisibleBatches());
            var update = new Feed(peer.SubscriptionId, State(peer, data.Through), data.Values, data.Gap);
            peer.After = data.Through;
            peer.Revision = Bench.Revision;
            peer.Send(new(Guid.Empty, null, Json(update)), peer.Policy);
        }
    }
}
