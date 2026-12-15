namespace Ate.Scripts;

// Test runs may share instruments through their per-operation leases. An explicit
// manual connection retains exclusive use of all its channels until disconnected.
internal sealed class BenchReservation : IDisposable
{
    private static readonly Dictionary<string, int> Owners = new(StringComparer.OrdinalIgnoreCase);
    private readonly string[] _names;
    private bool _disposed;
    internal static int InUse { get { lock (Owners) return Owners.Count; } }

    internal BenchReservation(LabPlan? lab, IEnumerable<string> stations, bool manual)
    {
        _names = stations.SelectMany(id => lab == null ? ["bench-" + id] :
            lab.Routes.Select(r => r.Resource.Replace("{station}", id)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        lock (Owners)
        {
            foreach (var name in _names)
                if (Owners.TryGetValue(name, out int count) && (manual || count < 0))
                    throw new InvalidOperationException($"虚拟资源 {name} 已用于{(count < 0 ? "手动操作" : "自动测试")}。");
            foreach (var name in _names) Owners[name] = manual ? -1 : Owners.GetValueOrDefault(name) + 1;
        }
    }

    public void Dispose()
    {
        lock (Owners)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var name in _names)
                if (Owners[name] <= 1) Owners.Remove(name);
                else Owners[name]--;
        }
    }
}
