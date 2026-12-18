using System.Security.Cryptography;
using System.Text.Json;
using Ate.Remote;
using static Ate.Remote.Protocol;

namespace Ate.Runner;

internal sealed partial class RemoteAccess
{
    private sealed record RequestEntry(Guid Owner, string Fingerprint, TaskCompletionSource<Reply> Completion);
    private readonly Dictionary<Guid, RequestEntry> _requests = [];
    private readonly Dictionary<Guid, (Guid RecoveryId, Operation Operation)> _operations = [];
    private Peer? _owner;
    private Guid _recovery;
    private long _epoch;
    private long _renewed;

    private void CheckTime()
    {
        if (_owner != null && _time.GetElapsedTime(_renewed) >= TimeSpan.FromSeconds(15)) LostOwner();
    }

    private void ReleaseOwner()
    {
        if (_owner == null) return;
        Audit("Release", _owner.Id);
        _owner = null;
        _recovery = Guid.Empty;
        Bench.SetLocalAllowed(true);
        Changed?.Invoke();
    }

    private void LostOwner() => ReleaseOwner();

    private void Expected(long revision, string? hash)
    {
        Require(revision == Bench.Revision, "RevisionChanged");
        Require(hash == Bench.ProfileHash, "StationProfileChanged");
    }

    private Lease Acquire(Peer peer, Acquire request)
    {
        Require(peer.Dynamic, "CapabilityMissing");
        if (Reason != null) throw new RemoteError(Reason);
        Expected(request.ExpectedRevision, request.ExpectedStationProfileHash);
        _owner = peer;
        _recovery = Guid.NewGuid();
        _renewed = _time.GetTimestamp();
        _epoch++;
        Bench.SetLocalAllowed(false);
        Changed?.Invoke();
        return new(_epoch, _recovery, Bench.Revision);
    }

    private void RequireLease(Peer peer, long epoch)
    {
        CheckTime();
        Require(_owner == peer && _epoch == epoch && peer.Live, "LeaseLost");
    }

    private Empty LeaseAction(Peer peer, string method, Control request)
    {
        RequireLease(peer, request.LeaseEpoch);
        if (method == "Renew") _renewed = _time.GetTimestamp();
        else ReleaseOwner();
        return new();
    }

    private Operation Query(Peer peer, StatusQuery query)
    {
        if (!_operations.TryGetValue(query.OriginalRequestId, out var known) || known.RecoveryId != query.RecoveryId)
            return new("unknown");
        peer.Queried.Add(query.OriginalRequestId);
        return known.Operation;
    }

    private void CheckActivation(Peer peer, Activation command)
    {
        RequireLease(peer, command.LeaseEpoch);
        Require(AllowActivate, "ActivationDenied");
        Require(!Bench.Occupied && !Bench.Blocked && !Bench.Recovering && !Library.Damaged &&
            !Bench.LoadFailed && !Library.NeedsConfirmation, "RunnerBusy");
        Expected(command.ExpectedRevision, command.ExpectedStationProfileHash);
        Require(command.ExpectedEffective == Bench.Package?.PackageId && command.ExpectedCurrent == Library.Versions.Current,
            "VersionChanged");
        Require(command.ExpectedPrevious == null || command.ExpectedPrevious == Library.Versions.Previous &&
            command.PackageId == command.ExpectedPrevious, "VersionChanged");
    }

    private async Task<ActivationResult> Activate(RunnerListener listener, Peer peer, Guid requestId, Activation command)
    {
        var work = await Post(listener, () =>
        {
            CheckActivation(peer, command);
            _operations[requestId] = (_recovery, new("pending"));
            return Library.Prepare(Bench, command, peer.Closed);
        });
        try
        {
            var prepared = await Task.Run(work, peer.Closed);
            return await Post(listener, () =>
            {
                CheckActivation(peer, command);
                var result = Library.Commit(Bench, requestId, prepared);
                _operations[requestId] = (_recovery, new("completed", PackageId:result.Current.PackageId));
                ReleaseOwner();
                return result with { Revision = Bench.Revision };
            });
        }
        catch
        {
            await Post(listener, () =>
            {
                _operations[requestId] = (_operations[requestId].RecoveryId, new("rejected"));
                return true;
            });
            throw;
        }
    }

    private async Task<object> Dispatch(RunnerListener listener, Peer peer, Command command)
    {
        var args = command.Data;
        switch (command.Method)
        {
            case "BeginUpload":
                var upload = args.As<Upload>();
                var ready = await Post(listener, () => BeginUpload(peer, upload));
                if (ready.Present != null)
                {
                    var verified = await Task.Run(() => Library.Read(upload.PackageId, peer.Closed), peer.Closed);
                    Require(verified.Bytes.Length == upload.Length && verified.Info == ready.Present, "PackageMismatch");
                }
                return ready;
            case "DescribeStations":
                var id = args.As<PackageQuery>().PackageId;
                var view = await Post(listener, () => (Bench.Profile, Bench.ProfileHash, Bench.Revision));
                var image = await Task.Run(() => Library.Read(id, peer.Closed), peer.Closed);
                var plan = PackageLibrary.DescribePlan(image, view.Profile, view.ProfileHash, view.Revision);
                return await Post(listener, () => { Expected(view.Revision, view.ProfileHash); return plan; });
            case "CommitUpload": return await CommitUpload(listener, peer, args.As<Commit>());
            case "Activate": return await Activate(listener, peer, command.RequestId, args.As<Activation>());
        }
        return await Post<object>(listener, () =>
        {
            Require(peer.Live, "Disconnected");
            CheckTime();
            return command.Method switch
            {
                "Snapshot" => State(peer),
                "Subscribe" => Subscribe(peer, args.As<Subscribe>()),
                "Packages" => Library.Describe(Bench, args.As<Page>()),
                "Acquire" => Acquire(peer, args.As<Acquire>()),
                "Renew" or "Release" => LeaseAction(peer, command.Method, args.As<Control>()),
                "OperationStatus" => Query(peer, args.As<StatusQuery>()),
                _ => throw new RemoteError("UnknownCommand")
            };
        });
    }

    private static string ErrorCode(Exception error) => error switch
    {
        RemoteError remote => remote.Code,
        JsonException or ArgumentException or InvalidOperationException => "BadRequest",
        InvalidDataException => "PackageInvalid",
        BatchBusyException => "Archiving",
        OperationCanceledException => "Cancelled",
        IOException or UnauthorizedAccessException => "StorageUnavailable",
        _ => "Failed"
    };

    internal async Task Handle(RunnerListener listener, Peer peer, Command command)
    {
        var id = command.RequestId;
        bool mutation = command.Method is "BeginUpload" or "CommitUpload" or "Acquire" or "Activate" or "Renew"
            or "Release" or "StartDebug" or "Pause" or "Step" or "Continue" or "Stop" or "Reattach";
        RequestEntry? entry = null;
        Reply result;
        try
        {
            Require(command.Target == listener.Target, "TargetChanged");
            Require(command.Method.Length <= 32 && command.Data.ValueKind == JsonValueKind.Object, "BadRequest");
            if (mutation)
            {
                string hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(command, Options)));
                var fresh = new RequestEntry(peer.Id, hash, new(TaskCreationOptions.RunContinuationsAsynchronously));
                var recorded = await Post(listener, () =>
                {
                    if (_requests.TryGetValue(id, out var prior)) return prior;
                    Require(_requests.Count < 32768, "Capacity");
                    _requests.Add(id, fresh);
                    return fresh;
                });
                if (recorded != fresh)
                {
                    Require(recorded.Owner == peer.Id && recorded.Fingerprint == hash, "RequestConflict");
                    peer.Send(await recorded.Completion.Task);
                    return;
                }
                entry = fresh;
            }
            var value = await Dispatch(listener, peer, command);
            result = new(id, null, Json(value));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            result = new(id, ErrorCode(error), Json(new Empty()));
        }
        if (mutation && command.Method != "Renew") Audit(command.Method, id, result.Error ?? "accepted");
        entry?.Completion.TrySetResult(result);
        if (peer.Live) peer.Send(result);
    }
}
