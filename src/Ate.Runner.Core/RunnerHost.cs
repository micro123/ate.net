using System.Text.Json;

namespace Ate.Runner;

internal sealed partial class RunnerHost : IDisposable
{
    internal RunnerInstance Instance { get; }
    internal RunnerBench Bench { get; }
    internal string Mode { get; }
    internal RunnerLedger Ledger { get; }
    internal PackageLibrary Library { get; }
    internal RemoteAccess Access { get; }
    private readonly LocalControl? _control;
    private readonly TaskCompletionSource _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task Shutdown => _exit.Task;
    internal void RequestExit() => _exit.TrySetResult();

    internal RunnerHost(RunnerInstance instance, Action<Action> post, StationProfile? profile, string mode, string? explicitFile = null, TimeProvider? clock = null)
    {
        Instance = instance;
        Mode = mode;
        Ledger = new(instance);
        Library = new(instance.State);
        Bench = new(post, instance.Storage, Ledger);
        Ledger.Recover(Bench, restoreViews: mode == "desktop").GetAwaiter().GetResult();
        if (!Bench.Recovering && !Ledger.Blocked)
        {
            if (profile != null) Bench.Configure(profile);
            if (explicitFile != null && !Library.Damaged) Bench.Load(explicitFile);
            else Library.Restore(Bench);
        }
        Access = new(this, clock);
        if (mode != "desktop") _control = new LocalControl(this);
    }

    internal void Promote()
    {
        if (!Bench.CanChange || Bench.Occupied || Bench.Package == null || Library.Damaged)
            throw new InvalidOperationException("存在未交接任务或运行包不可用。");
        var id = Bench.Package.PackageId;
        if (Library.Find(id) == null)
            Library.Store(PackageLibrary.Verify(Bench.LocalFile!, id, default));
        var command = new Remote.Activation(0, Bench.Revision, Bench.ProfileHash, id, id, Library.Versions.Current);
        var work = Library.Prepare(Bench, command, default)();
        Library.Commit(Bench, Guid.NewGuid(), work);
    }

    internal string Manage(string[] args)
    {
        switch (args)
        {
            case ["status"]: break;
            case ["exit"]: StopAll(); break;
            case ["enable", var address, var service] when int.TryParse(service, out var port):
                Access.Enable(address, port);
                break;
            case ["disable"]: Access.Disable(); break;
            case ["stop-debug", var debugId] when Guid.TryParse(debugId, out var debug):
                Access.StopDebug(debug);
                break;
            case ["permissions", var activate, var history] when bool.TryParse(activate, out var allow) &&
                    bool.TryParse(history, out var read):
                Access.SetPolicy(allow, read);
                break;
            case ["restore"] when Bench.CanChange && !Bench.Occupied:
                Library.Restore(Bench, confirm:true);
                break;
            case ["interrupt", var id, var reason] when Guid.TryParse(id, out var batch) && !Bench.AnyRunning && Bench.LocalAllowed:
                Ledger.MarkInterrupted(batch, reason);
                break;
            default: throw new ArgumentException("未知本机管理指令。");
        }
        return JsonSerializer.Serialize(new
        {
            RunnerId = Instance.Id, Instance.BootId, Mode, Listening = Access.Endpoint != null,
            Address = Access.Endpoint?.ToString(), Access.Connections, Access.Controller, Access.Discovery,
            Debug = Access.ActiveDebug, Access.AllowActivate, Access.AllowHistory, Access.AuditFailed, Bench.BlockReason,
            Bench.AnyRunning, Bench.AnyReceipt, Bench.Revision, Bench.LocalAllowed, Bench.Recovering, Ledger.Holds,
            Resources = Bench.Package?.Resources,
            Stations = Bench.Ids.Select(id => new { Id = id, Bench[id].State, Bench[id].Job.BatchId, Bench[id].Job.Phase, Bench[id].Job.ReceiptPending })
        });
    }

    internal Task Pending => Task.WhenAll(Bench.Pending, Access.Pending);

    internal void StopAll()
    {
        Access.Disable();
        Bench.StopAll();
    }

    public void Dispose()
    {
        Access.Disable();
        _control?.Dispose();
        Bench.Package?.Dispose();
    }
}
