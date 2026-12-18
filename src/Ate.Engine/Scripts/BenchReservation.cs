namespace Ate.Scripts;

// Test runs may share instruments through their per-operation leases. An explicit
// manual connection retains exclusive use of all its channels until disconnected.
internal sealed class BenchReservation : IDisposable
{
    private static readonly Dictionary<string, (int Count, InstrumentAccess Access)> Owners = new(StringComparer.OrdinalIgnoreCase);
    private readonly string[] _names;
    private bool _disposed;
    internal static int InUse { get { lock (Owners) return Owners.Count; } }

    internal BenchReservation(StationPlan plan, StationInput[] inputs) : this(plan.Ports(inputs), false) { }

    internal BenchReservation(LabPlan? lab, IEnumerable<string> stations, bool manual)
        : this(stations.SelectMany(id => lab == null ? [new InstrumentPort("bench-" + id, "", InstrumentAccess.Exclusive)] :
            lab.Routes.Select(r => new InstrumentPort(r.Resource.Replace("{station}", id), r.Channel, InstrumentAccess.Exclusive))), manual) { }

    private BenchReservation(IEnumerable<InstrumentPort> ports, bool manual)
    {
        var needs = ports.DistinctBy(p => p.Resource, StringComparer.OrdinalIgnoreCase).ToArray();
        _names = needs.Select(p => p.Resource).ToArray();
        lock (Owners)
        {
            foreach (var port in needs)
                if (Owners.TryGetValue(port.Resource, out var owner))
                {
                    if (manual || owner.Count < 0)
                        throw new InvalidOperationException($"虚拟资源 {port.Resource} 已用于{(owner.Count < 0 ? "手动操作" : "自动测试")}。");
                    if (port.Access != owner.Access)
                        throw new InvalidOperationException($"{port.Resource} 与当前执行任务的共享方式不符。");
                }
            foreach (var port in needs)
                Owners[port.Resource] = (manual ? -1 : Owners.GetValueOrDefault(port.Resource).Count + 1, port.Access);
        }
    }

    public void Dispose()
    {
        lock (Owners)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var name in _names)
            {
                var owner = Owners[name];
                if (owner.Count <= 1) Owners.Remove(name);
                else Owners[name] = (owner.Count - 1, owner.Access);
            }
        }
    }
}
