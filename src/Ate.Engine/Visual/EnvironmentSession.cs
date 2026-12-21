using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Ate.Scripts;
using SimpleSharp.TestEngine;

namespace Ate.Visual;

// Keep the Visual/7 API, directory layout and Runner commands compatible.
public sealed record ResourceIntent(string Key, string Resource, Guid Generation, Guid Session, DateTimeOffset Created)
{
    internal static string Root(string storage) => Path.Combine(storage, ".environment");

    public static ResourceIntent[] Pending(string storage) =>
        [.. TestHardwareLedger.PendingEnvironmentResources(Root(storage))
            .Select(h => new ResourceIntent(h.Key, h.Resource, h.Generation, h.Session, h.Created))];

    internal static void CheckAvailable(string storage, IEnumerable<string> resources)
    {
        var names = resources.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (Pending(storage).FirstOrDefault(h => names.Contains(h.Resource)) is { } hold)
            throw new InvalidOperationException(hold.Resource + " 上次退出未确认，需复核 " + hold.Generation);
    }

    public void Review(string storage, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 200) throw new InvalidDataException("需要本机复核原因");
        BenchReservation.Idle(Resource, () => TestHardwareLedger.ConfirmEnvironmentResource(Root(storage),
            new(Key, Resource, Generation, Session, Created), reason));
    }
}

internal sealed class EnvironmentOwner(params EnvironmentServiceFactory[] factories) : IDisposable
{
    private EnvironmentSession? _current;
    private bool _closed;
    private Lazy<bool>? _close;
    internal EnvironmentSession Get(string storage,VisualProject project,StationPlan plan)
    {
        lock(this)
        {
            ObjectDisposedException.ThrowIf(_closed,this);
            var current=_current??=new(storage,project,plan,factories);
            if(current.Storage!=Path.GetFullPath(storage)) throw new InvalidOperationException("同一环境不可跨运行目录");
            return current;
        }
    }
    internal ResourceView[] Snapshot() { lock(this) return _current?.Snapshot()??[]; }
    public void Dispose()
    {
        Lazy<bool> closing;
        lock (this)
        {
            _closed = true;
            closing = _close ??= new(() => { _current?.Close(); return true; });
        }
        _ = closing.Value;
    }
}

internal sealed class EnvironmentSession
{
    private readonly TestEnvironmentSession _session;
    private readonly TestEnvironment _env;
    private readonly EnvironmentServices _services = new();
    private readonly BenchReservation _owner;
    private readonly Dictionary<string, ResourceBinding> _bindings;
    private readonly ConcurrentDictionary<string, double> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _last = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string,SemaphoreSlim> _communication=new(StringComparer.OrdinalIgnoreCase);
    internal async Task<T> InvokeAsync<T>(ResourceBinding route,string station,Func<Task<T>> invoke,CancellationToken cancellation)
    {
        var resource=route.Port.Resource;
        var gate=_communication.GetOrAdd(resource,_=>new(1,1));
        await gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if(!_session.IsHeldBy(route.Key,station) || Status(route.Key).State!=TestEnvironmentResourceState.InUse)
                throw new InvalidOperationException("仪表调用缺少有效通道占用 "+route.Key);
            try { return await invoke().ConfigureAwait(false); }
            catch
            {
                // Quarantine the whole simulated instrument before any other channel can issue I/O.
                Trip("测量调用未确认",resource);
                throw;
            }
        }
        finally { gate.Release(); }
    }

    private readonly object _logGate = new();
    private readonly string _events;
    private long _event;

    internal Guid Id => _session.Id;
    internal readonly string Storage;
    internal readonly TestVariableScope Globals;
    internal readonly object ValuesGate = new();
    internal long Sequence;
    internal readonly Dictionary<string, ResourceBinding[]> Routes;

    private static string? State(ResourceRule rule) => rule.Lifetime == ResourceLifetime.Shared
        ? rule.Setpoint.ToString("R", CultureInfo.InvariantCulture) : null;

    internal EnvironmentSession(string storage, VisualProject project, StationPlan plan, params EnvironmentServiceFactory[] factories)
    {
        Storage = Path.GetFullPath(storage);
        _env = project.Program!.Environment;
        Routes = plan.Ids.ToDictionary(id => id, id => ResourceRules.For(project, plan, id));
        _bindings = Routes.Values.SelectMany(routes => routes).DistinctBy(r => r.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(b => b.Key, StringComparer.OrdinalIgnoreCase);
        var resources = _bindings.Values.Select(b => new TestEnvironmentResource(b.Port.Resource,
            b.Port.Access == InstrumentAccess.Channels ? b.Port.Channel : null, State(b.Rule), b.Rule.HoldUntilClose));
        _owner = new(plan, [.. plan.Ids.Select(id => new StationInput(id, ""))], true);
        try
        {
            var root = ResourceIntent.Root(Storage);
            Directory.CreateDirectory(root);
            _session = new(root, resources, VerifyCleanup, Fault, Closing);
            _events = Path.Combine(root, Id + ".jsonl");
            try
            {
                Globals = ValueSpace.Init(_env.Globals, "G.", [], key => throw new InvalidDataException(key));
                Event("环境初始化");
                _services.Open(new(Id,project.Name,project.Program.Flow.Title,Array.AsReadOnly(plan.Ids.ToArray())),factories);
                Actions(_env.Initialize);
            }
            catch
            {
                try { Fault(null, "初始化失败"); }
                finally { _session.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
                throw;
            }
        }
        catch
        {
            try { _services.Dispose(); } finally { _owner.Dispose(); }
            throw;
        }
    }

    internal void Event(string action,string station="",string key="",Guid? generation=null)
    {
        lock(_logGate)
        {
            var entry=new{Sequence=++_event,At=DateTimeOffset.UtcNow,Station=station,Resource=key,Generation=generation,Action=action};
            File.AppendAllText(_events,JsonSerializer.Serialize(entry)+Environment.NewLine);
        }
    }
    private TestEnvironmentSnapshot Status(string key) =>
        _session.Snapshot().Single(s => s.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    internal ResourceView[] Snapshot() => [.. _session.Snapshot().Select(s => new ResourceView(
        s.Key.Replace('\u001f', '/'), s.State switch
        {
            TestEnvironmentResourceState.Available => "可用",
            TestEnvironmentResourceState.InUse => "使用中",
            TestEnvironmentResourceState.Cleaning => "清理中",
            TestEnvironmentResourceState.Quarantined => "已隔离",
            _ => "已关闭"
        }, [.. s.Users], [.. s.Waiting], _values.GetValueOrDefault(s.Key), s.Generation ?? Guid.Empty,
        s.Reason ?? _last.GetValueOrDefault(s.Key, "")))];

    internal CancellationToken Register(string station, CancellationToken parent) =>
        _session.Register(station, Routes[station].Select(b => b.Key), parent);

    internal void Leave(string station) => _session.Leave(station);

    internal void CheckExtensions(StationInput[] stations)
    {
        foreach (var route in stations.SelectMany(s => Routes[s.Id]).Where(b => b.Extension))
            if (Status(route.Key).State == TestEnvironmentResourceState.Quarantined)
                throw new InvalidOperationException(route.Key + " 已隔离，禁止建立设备会话");
    }

    internal void Trip(string reason, string? resource = null) => _session.Quarantine(reason, resource);

    private void Fault(string? resource, string reason)
    {
        Event("环境异常 " + reason, key: resource ?? "");
        try { Actions(_env.Fault, affected: resource); }
        finally { _services.Fault(resource,reason,message=>Event(message)); }
    }

    internal void Actions(string[] actions,string? station=null,ProgramStep? call=null,string? affected=null)
    {
        List<Exception> errors=[];
        foreach(string action in actions)
        {
            try
            {
                var parts=action.Split(' ',2);
                if(parts[0]!="log")
                {
                    var role=call?.Roles?.GetValueOrDefault(parts[1],parts[1])??parts[1];
                    var routes=station==null ? Routes.Values.SelectMany(r=>r) : Routes[station].AsEnumerable();
                    foreach(var b in routes.Where(b=>b.Rule.Role==role && (affected==null || b.Port.Resource.Equals(affected,StringComparison.OrdinalIgnoreCase))))
                    {
                        var slot = Status(b.Key);
                        if (parts[0] == "check" && slot.State == TestEnvironmentResourceState.Quarantined)
                            throw new InvalidOperationException(slot.Reason);
                        if (parts[0] == "reset" && slot.Generation != null &&
                            slot.State != TestEnvironmentResourceState.Cleaning &&
                            (station == null ? slot.Users.Count == 0 : _session.IsHeldBy(b.Key, station)))
                            _values[b.Key] = 0;
                    }
                }
                Event(action,station??"");
            }
            catch(Exception e) { errors.Add(e); }
        }
        if(errors.Count!=0) throw new AggregateException(errors);
    }
    internal void Set(ResourceBinding route, string station, double value)
    {
        if (!_session.IsHeldBy(route.Key, station) ||
            route.Rule.Lifetime == ResourceLifetime.Shared && route.Rule.Setpoint != value)
            throw new InvalidOperationException(route.Key + " 未授权修改");
        _values[route.Key] = value;
    }

    private sealed class Usage(EnvironmentSession owner, TestEnvironmentLease lease) : IAsyncDisposable
    {
        private readonly Lazy<Task> _done = new(() => owner.Release(lease));
        public ValueTask DisposeAsync() => new(_done.Value);
    }

    private async Task Release(TestEnvironmentLease lease)
    {
        try
        {
            foreach (var hold in lease.Holds)
            {
                var message = "释放 " + lease.Id;
                _last[hold.Key] = message;
                Event(message, lease.Station, hold.Key, hold.Generation);
            }
        }
        finally { await lease.DisposeAsync().ConfigureAwait(false); }
    }

    internal async Task<IAsyncDisposable?> Acquire(string station, IEnumerable<ResourceBinding> requested, CancellationToken token)
    {
        var bindings = requested.DistinctBy(r => r.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        if (bindings.Length == 0) return null;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
        var pending = _session.AcquireAsync(station, bindings.Select(b => new TestEnvironmentClaim(b.Key, State(b.Rule))), request.Token);
        if (!pending.IsCompleted)
        {
            try { foreach (var binding in bindings) Event("等待", station, binding.Key); }
            catch
            {
                // A diagnostic write must not strand an in-flight grant.
                request.Cancel();
                try { await (await pending.ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false); }
                catch (OperationCanceledException) when (pending.IsCanceled) { }
                throw;
            }
        }
        var lease = await pending.ConfigureAwait(false);
        try
        {
            foreach (var hold in lease.Holds)
            {
                var rule = _bindings[hold.Key].Rule;
                if (rule.Lifetime == ResourceLifetime.Shared) _values[hold.Key] = rule.Setpoint;
                var action = "取得 " + lease.Id;
                _last[hold.Key] = action;
                Event(action, station, hold.Key, hold.Generation);
            }
            return new Usage(this, lease);
        }
        catch { await lease.DisposeAsync().ConfigureAwait(false); throw; }
    }

    private async Task<bool> VerifyCleanup(TestResourceHold hold, string? station)
    {
        var binding = _bindings[hold.Key];
        var rule = binding.Rule;
        bool passive = binding.Extension && _env.Segmented;
        Event(passive ? "只读设备交接，禁止复位" : "正在确认关断", station ?? "", hold.Key, hold.Generation);
        if (rule.CleanupDelayMs > 0) await Task.Delay(rule.CleanupDelayMs).ConfigureAwait(false);
        if (rule.RefuseCleanup) return false;
        if (!passive)
        {
            _values[hold.Key] = 0;
            if (_values[hold.Key] != 0) return false;
        }
        _last[hold.Key] = "清理已确认";
        Event("清理已确认", station ?? "", hold.Key, hold.Generation);
        return true;
    }

    private Task Closing()
    {
        Actions(_env.Close);
        return Task.CompletedTask;
    }

    internal void Close()
    {
        try
        {
            try { _session.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            catch { Event("环境清理未确认"); throw; }
            Event("环境已关闭");
        }
        finally
        {
            try { _services.Dispose(); }
            finally { _owner.Dispose(); }
        }
    }
}
