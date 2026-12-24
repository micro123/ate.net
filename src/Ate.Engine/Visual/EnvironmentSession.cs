using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Ate.Scripts;
using Ate.Devices;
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
    private IReadOnlySet<string>? _roles;
    private int _running;
    private bool _closed;
    private Lazy<bool>? _close;

    internal sealed class Run(EnvironmentOwner owner, EnvironmentSession session) : IDisposable
    {
        internal EnvironmentSession Session => session;
        public void Dispose() { lock (owner) owner._running--; }
    }

    internal Run Enter(string storage, VisualProject project, StationPlan plan, IReadOnlySet<string>? roles, bool transient)
    {
        // An independent multi-station program or an environment with shared state
        // must keep its resource pool and global variables across product changes.
        if (!transient && (factories.Length != 0 || plan.Independent && plan.Ids.Length > 1 ||
            project.Program!.Environment is not { Globals.Length:0, Resources.Length:0,
                Initialize.Length:0, Fault.Length:0, Close.Length:0 })) roles = null;
        lock (this)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (_current != null && _current.Storage != Path.GetFullPath(storage))
                throw new InvalidOperationException("同一环境不可跨运行目录");
            if (_current != null && !(_roles == roles || _roles != null && roles != null && _roles.SetEquals(roles)))
            {
                if (_running != 0) throw new InvalidOperationException("请在工位空闲后切换设备范围。");
                _current.Close();
                _current = null;
            }
            var session = Get(storage, project, plan, roles);
            _roles = roles;
            _running++;
            return new(this,session);
        }
    }

    internal EnvironmentSession Get(string storage,VisualProject project,StationPlan plan, IReadOnlySet<string>? roles=null)
    {
        lock(this)
        {
            ObjectDisposedException.ThrowIf(_closed,this);
            var current=_current??=new(storage,project,plan,roles,factories);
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
    private readonly object _deviceGate = new();
    private IDeviceBatch? _devices;
    private bool _closingDevices;
    internal IDeviceBatch Devices(BoundDevice[] bindings)
    {
        lock (_deviceGate)
        {
            ObjectDisposedException.ThrowIf(_closingDevices,this);
            return _devices ??= DeviceHost.Current.Prepare(bindings,this);
        }
    }
    private readonly Dictionary<string, ResourceBinding> _bindings;
    private readonly ConcurrentDictionary<string, double> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _last = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string,SemaphoreSlim> _communication=new(StringComparer.OrdinalIgnoreCase);
    internal async Task<bool> VerifyConnection(string resource, bool output, Func<CancellationToken,Task<bool>> verify, CancellationToken token)
    {
        var gate=_communication.GetOrAdd(resource,_=>new(1,1));
        while (true)
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var slots=_session.Snapshot().Where(s=>_bindings[s.Key].Port.Resource.Equals(resource,StringComparison.OrdinalIgnoreCase)).ToArray();
                if(slots.Length==0 || slots.Any(s=>s.State is TestEnvironmentResourceState.Quarantined or TestEnvironmentResourceState.Closed))
                    return false;
                // A simultaneous station may be holding an enabled output. Never probe or
                // disturb it until the environment has finished the registered restoration.
                if ((!output || !_restorations.ContainsKey(resource)) && slots.All(s=>s.State!=TestEnvironmentResourceState.Cleaning))
                {
                    try
                    {
                        if (await verify(token).ConfigureAwait(false)) return true;
                        throw new IOException("通信会话未通过安全状态核验。");
                    }
                    catch { Trip("通信会话安全状态未确认",resource); throw; }
                }
            }
            finally { gate.Release(); }
            await Task.Delay(15,token).ConfigureAwait(false);
        }
    }
    private sealed record Restoration(string Station, Guid Generation, Func<CancellationToken,Task<string>> Verify);
    private readonly ConcurrentDictionary<string,Restoration> _restorations = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentBag<Task> _faultCleanup = [];
    internal async Task<T> InvokeAsync<T>(ResourceBinding route,string station,Func<Task<T>> invoke,CancellationToken cancellation,
        Func<CancellationToken,Task<string>>? restore = null)
    {
        var resource=route.Port.Resource;
        var gate=_communication.GetOrAdd(resource,_=>new(1,1));
        await gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if(!_session.IsHeldBy(route.Key,station) || Status(route.Key) is not
                { State:TestEnvironmentResourceState.InUse, Generation:{ } generation })
                throw new InvalidOperationException("仪表调用缺少有效通道占用 "+route.Key);
            try
            {
                if (restore != null)
                {
                    var obligation = _restorations.GetOrAdd(route.Key, new Restoration(station, generation, restore));
                    if (obligation.Generation != generation || obligation.Station != station)
                        throw new InvalidOperationException("设备恢复义务与当前占用不一致。");
                }
                return await invoke().ConfigureAwait(false);
            }
            catch
            {
                // An interrupted output operation can leave a live instrument. Make a bounded
                // best effort while we still own the communication gate. Never clear the hold here.
                if (_restorations.TryRemove(route.Key,out var pending) && pending.Generation==generation)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    try
                    {
                        var evidence=await pending.Verify(timeout.Token).ConfigureAwait(false);
                        Event("异常恢复回读 "+evidence,station,route.Key,generation);
                    }
                    catch (Exception e) when (e is not OutOfMemoryException) { /* quarantine below */ }
                }
                // Quarantine the whole simulated instrument before any other channel can issue I/O.
                Trip("设备调用未确认",resource);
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

    internal EnvironmentSession(string storage, VisualProject project, StationPlan plan, IReadOnlySet<string>? roles, params EnvironmentServiceFactory[] factories)
    {
        Storage = Path.GetFullPath(storage);
        _env = project.Program!.Environment;
        Routes = plan.Ids.ToDictionary(id => id, id => ResourceRules.For(project, plan, id).Where(r=>roles == null || roles.Contains(r.Rule.Role)).ToArray());
        _bindings = Routes.Values.SelectMany(routes => routes).DistinctBy(r => r.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(b => b.Key, StringComparer.OrdinalIgnoreCase);
        var resources = _bindings.Values.Select(b => new TestEnvironmentResource(b.Port.Resource,
            b.Port.Access == InstrumentAccess.Channels ? b.Port.Channel : null, State(b.Rule), b.Rule.HoldUntilClose));
        _owner = new(plan, [.. plan.Ids.Select(id => new StationInput(id, ""))], true, roles);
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

    internal CancellationToken Register(string station, CancellationToken parent, ResourceBinding[]? routes = null) =>
        _session.Register(station, (routes ?? Routes[station]).Select(b => b.Key), parent);

    internal void Leave(string station) => _session.Leave(station);

    internal void CheckExtensions(StationInput[] stations, IReadOnlySet<string>? roles = null)
    {
        foreach (var route in stations.SelectMany(s => Routes[s.Id]).Where(b => b.Extension && (roles == null || roles.Contains(b.Rule.Role))))
            if (Status(route.Key).State == TestEnvironmentResourceState.Quarantined)
                throw new InvalidOperationException(route.Key + " 已隔离，禁止建立设备会话");
    }

    internal void Trip(string reason, string? resource = null) => _session.Quarantine(reason, resource);

    private async Task RecoverAsync(string key,Restoration pending)
    {
        var gate=_communication[_bindings[key].Port.Resource];
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await gate.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                var evidence=await pending.Verify(timeout.Token).ConfigureAwait(false);
                Event("异常恢复回读 "+evidence,pending.Station,key,pending.Generation);
            }
            finally { gate.Release(); }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Event("异常恢复未确认",pending.Station,key,pending.Generation);
        }
    }

    private void Fault(string? resource, string reason)
    {
        // Quarantined holds bypass normal handover. Still attempt shutdown under the same gate.
        foreach (var key in _restorations.Keys)
            if ((resource == null || _bindings[key].Port.Resource.Equals(resource, StringComparison.OrdinalIgnoreCase)) &&
                _restorations.TryRemove(key,out var pending)) _faultCleanup.Add(RecoverAsync(key,pending));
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
        finally
        {
            try { await lease.DisposeAsync().ConfigureAwait(false); }
            finally { if (!_faultCleanup.IsEmpty) await Task.WhenAll(_faultCleanup).ConfigureAwait(false); }
        }
    }

    internal async Task<IAsyncDisposable?> Acquire(string station, IEnumerable<ResourceBinding> requested, CancellationToken token)
    {
        var routes = requested.ToArray();
        var bindings = routes.DistinctBy(r => r.Key, StringComparer.OrdinalIgnoreCase).ToArray();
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
            // Check the complete request after ownership transfers and before issuing any
            // commands. A refused transition is a configuration error, not a failed I/O.
            if (_env.Segmented && routes.Any(r=>r.Extension))
                _devices?.CheckReservation(station,routes.Select(r=>r.Rule.Role).ToHashSet());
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
        bool segmented = binding.Extension && _env.Segmented;
        if (segmented && binding.Port.Access == InstrumentAccess.Exclusive)
        {
            // The resource stays in Cleaning until the transport confirms every register.
            // Cancellation of the DUT must not cancel its independent cleanup budget.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var gate = _communication.GetOrAdd(binding.Port.Resource, _ => new(1,1));
            await gate.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                if (Status(hold.Key).State != TestEnvironmentResourceState.Cleaning)
                    throw new InvalidOperationException("设备已隔离，不能继续交接。");
                if (_restorations.TryRemove(hold.Key, out var restore))
                {
                    if (restore.Station != station || restore.Generation != hold.Generation)
                        throw new InvalidOperationException("恢复动作不属于当前工位和占用代次。");
                    var verified = await restore.Verify(timeout.Token).ConfigureAwait(false);
                    Event("恢复回读已确认 " + verified, station, hold.Key, hold.Generation);
                }
                else Event("未写入配置，免复位", station ?? "", hold.Key, hold.Generation);
            }
            finally { gate.Release(); }
        }
        else Event(segmented ? "未写入配置，免复位" : "正在确认关断", station ?? "", hold.Key, hold.Generation);
        if (rule.CleanupDelayMs > 0) await Task.Delay(rule.CleanupDelayMs).ConfigureAwait(false);
        if (rule.RefuseCleanup) return false;
        if (!segmented)
        {
            _values[hold.Key] = 0;
            if (_values[hold.Key] != 0) return false;
        }
        _last[hold.Key] = "清理已确认";
        Event("清理已确认", station ?? "", hold.Key, hold.Generation);
        return true;
    }

    private async Task Closing()
    {
        IDeviceBatch? devices;
        lock(_deviceGate) { _closingDevices=true; devices=_devices; }
        try
        {
            await Task.WhenAll(_faultCleanup).ConfigureAwait(false);
            Actions(_env.Close);
        }
        finally { if (devices!=null) await devices.DisposeAsync().ConfigureAwait(false); }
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
