namespace Ate.Scripts;

// Test runs may share instruments through their per-operation leases. An explicit
// manual connection retains exclusive use of all its channels until disconnected.
internal sealed class BenchReservation : IDisposable
{
    // A batch opens its simulation sessions before submitting stations. Budget the distinct live
    // resources across hosts, including queued jobs, rather than just the number of running stations.
    internal const int DeviceLimit = 256, WorkerLimit = 32;
    private sealed record Owner(int Count, InstrumentAccess Access, bool WholeRun, int Scripts);
    private static readonly Dictionary<string, Owner> Owners = new(StringComparer.OrdinalIgnoreCase);
    private readonly InstrumentPort[] _needs;
    private bool _disposed;
    internal static int InUse { get { lock (Owners) return Owners.Count; } }

    internal BenchReservation(StationPlan plan, StationInput[] inputs, bool environment=false, IReadOnlySet<string>? roles=null) : this(plan.Ports(inputs, roles), environment) { }

    internal void CheckAvailable(string storage) => Visual.ResourceIntent.CheckAvailable(storage,_needs.Select(p=>p.Resource));

    internal static void Idle(string resource, Action review)
    {
        lock(Owners)
        {
            if(Owners.ContainsKey(resource)) throw new InvalidOperationException("仍有活动的设备会话");
            review();
        }
    }

    internal BenchReservation(LabPlan? lab, IEnumerable<string> stations, bool manual)
        : this(stations.SelectMany(id => lab == null ? [new InstrumentPort("bench-" + id, "", InstrumentAccess.Exclusive)] :
            lab.Routes.Select(r => new InstrumentPort(r.Resource.Replace("{station}", id), r.Channel, InstrumentAccess.Exclusive))), manual) { }

    private BenchReservation(IEnumerable<InstrumentPort> ports, bool manual)
    {
        _needs = ports.DistinctBy(p => p.Resource, StringComparer.OrdinalIgnoreCase).ToArray();
        lock (Owners)
        {
            int devices = Owners.Values.Count(o => o.WholeRun), workers = Owners.Values.Count(o => o.Scripts > 0);
            foreach (var port in _needs)
            {
                bool wholeRun = port.DeviceLanguage != null;
                if (Owners.TryGetValue(port.Resource, out var owner))
                {
                    if (manual || owner.Count < 0)
                        throw new InvalidOperationException($"虚拟资源 {port.Resource} 已用于{(owner.Count < 0 ? "手动操作" : "自动测试")}。");
                    if (port.Access != owner.Access)
                        throw new InvalidOperationException($"{port.Resource} 与当前执行任务的共享方式不符。");
                    if (wholeRun != owner.WholeRun)
                        throw new InvalidOperationException($"{port.Resource} 已按不同的资源租约方式使用，请等待当前任务结束。");
                }
                else if (wholeRun) devices++;
                if (port.DeviceLanguage == "JavaScript" && owner is not { Scripts: > 0 }) workers++;
            }
            if (devices > DeviceLimit || workers > WorkerLimit)
                throw new InvalidOperationException($"仿真资源超出容量。每个宿主进程最多预约 {DeviceLimit} 台设备和 {WorkerLimit} 个设备脚本进程，请减少独立资源或调整并发。");
            foreach (var port in _needs)
            {
                var prior = Owners.GetValueOrDefault(port.Resource);
                Owners[port.Resource] = new(manual ? -1 : (prior?.Count ?? 0) + 1, port.Access,
                    port.DeviceLanguage != null, (prior?.Scripts ?? 0) + (port.DeviceLanguage == "JavaScript" ? 1 : 0));
            }
        }
    }

    public void Dispose()
    {
        lock (Owners)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var port in _needs)
            {
                string name = port.Resource;
                var owner = Owners[name];
                if (owner.Count <= 1) Owners.Remove(name);
                else Owners[name] = owner with { Count = owner.Count - 1,
                    Scripts = owner.Scripts - (port.DeviceLanguage == "JavaScript" ? 1 : 0) };
            }
        }
    }
}
