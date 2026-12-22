using System.Collections.Immutable;

namespace Ate.DeviceSdk;

/// <summary>Names refer to functions of a physical port, never to a test program's role names.</summary>
public sealed record DeviceTransition(string From, string To, string Policy);

public sealed record CompositePort(string Id, ImmutableArray<string> Functions,
    ImmutableArray<ImmutableArray<string>> AllowTogether, ImmutableArray<DeviceTransition> Transitions)
{
    public void Validate()
    {
        if (!DeviceFamily.ValidId(Id) || Functions.IsDefaultOrEmpty || Functions.Length > 16 ||
            Functions.Any(f => !DeviceFamily.ValidId(f)) || Functions.Distinct().Count() != Functions.Length ||
            AllowTogether.IsDefault || AllowTogether.Length > 64 || Transitions.IsDefault || Transitions.Length > 64)
            throw new InvalidDataException("端口标识、功能或组合数量无效。");
        foreach (var row in AllowTogether)
            if (row.IsDefaultOrEmpty || row.Length > Functions.Length || row.Any(f => !Functions.Contains(f)) ||
                row.Distinct().Count() != row.Length)
                throw new InvalidDataException($"{Id} 的并用组合存在未知或重复功能。");
        if (Transitions.Any(t => t == null || !Functions.Contains(t.From) || !Functions.Contains(t.To) ||
            t.From == t.To || !DeviceFamily.ValidId(t.Policy)) ||
            Transitions.DistinctBy(t => (t.From, t.To)).Count() != Transitions.Length)
            throw new InvalidDataException($"{Id} 的交接路径无效或重复。");
    }

    // A partially overlapping row is never evidence for a larger group.
    public bool Allows(IEnumerable<string> required)
    {
        var items = required.ToArray();
        return items.Length switch
        {
            0 => true,
            1 => Functions.Contains(items[0]),
            _ => items.Distinct().Count() == items.Length && AllowTogether.Any(row => items.All(row.Contains))
        };
    }

    public CompositePort Normalize()
    {
        Validate();
        var rows = AllowTogether.Select(r => r.Order(StringComparer.Ordinal).ToImmutableArray())
            .DistinctBy(r => string.Join(",", r)).ToArray();
        var maximal = rows.Where(row => !rows.Any(other => other.Length > row.Length && row.All(other.Contains))).ToList();
        foreach (var key in Functions.Where(f => !maximal.Any(row => row.Contains(f)))) maximal.Add([key]);
        return this with { AllowTogether = [..maximal] };
    }
}

public sealed record DeviceUsage(string Port, string Function, double Watts = 0);

/// <summary>One model's physical topology. The host separately approves contracts, methods and switching policies.</summary>
public sealed record CompositeDevice(string Model, ImmutableArray<CompositePort> Ports, bool IndependentPorts,
    double PowerLimitW)
{
    public void Validate()
    {
        if (!DeviceFamily.ValidId(Model) || Ports.IsDefaultOrEmpty || Ports.Length > 16 ||
            Ports.Any(p => p == null) || Ports.DistinctBy(p => p.Id).Count() != Ports.Length ||
            !double.IsFinite(PowerLimitW) || PowerLimitW <= 0)
            throw new InvalidDataException("复合设备型号、端口或整机功率上限无效。");
        foreach (var port in Ports) port.Validate();
    }

    public CompositePort Port(string id) => Ports.SingleOrDefault(p => p.Id == id)
        ?? throw new InvalidDataException($"{Model} 未提供端口 {id}。");

    /// <summary>Check the complete set held simultaneously on ONE physical instrument.</summary>
    public string? Conflict(IEnumerable<DeviceUsage> demand)
    {
        var uses = demand.ToArray();
        if (uses.Any(u => u == null || !double.IsFinite(u.Watts) || u.Watts < 0))
            return "功率需求无效。";
        foreach (var group in uses.GroupBy(u => u.Port))
        {
            var port = Ports.FirstOrDefault(p => p.Id == group.Key);
            if (port == null) return $"{Model} 未提供端口 {group.Key}。";
            var functions = group.Select(u => u.Function).ToArray();
            if (functions.Any(f => !port.Functions.Contains(f))) return $"{port.Id} 缺少所需功能。";
            if (functions.Distinct().Count() != functions.Length) return $"{port.Id} 同一功能已占用，不能重复分配。";
            if (!port.Allows(functions)) return $"{port.Id} 的所选功能互斥，没有覆盖全部功能的并用组合。";
        }
        if (!IndependentPorts && uses.Select(u => u.Port).Distinct().Count() > 1)
            return "多个端口共用资源，只能启用一个端口。";
        double total = uses.Sum(u => u.Watts);
        if (total > PowerLimitW) return $"合计 {total:G8} W，整机上限 {PowerLimitW:G8} W，超出 {total - PowerLimitW:G8} W。";
        return null;
    }

    public string? Handoff(DeviceUsage from, DeviceUsage to)
    {
        if (from.Port != to.Port) return IndependentPorts ? null : "共用资源，未声明跨端口交接策略。";
        var port = Port(from.Port);
        if (!port.Functions.Contains(from.Function) || !port.Functions.Contains(to.Function))
            return $"{port.Id} 缺少交接所需的功能。";
        if (from.Function == to.Function) return null;
        return port.Transitions.Any(t => t.From == from.Function && t.To == to.Function)
            ? null : $"{port.Id} 未声明 {from.Function} → {to.Function} 的交接策略。";
    }
}
