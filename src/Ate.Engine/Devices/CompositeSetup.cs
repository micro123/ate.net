using System.Text.Json.Serialization;
using Ate.DeviceSdk;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Devices;

/// <summary>Portable simulation wiring. Station profiles may override the instrument name and port.</summary>
public sealed record CompositeBinding(string Role, string Model, string Instrument, string Port);

// The required operating point stays with the role when its physical binding changes.
public sealed record DeviceWorkPoint(string Role, double Voltage, double Current)
{
    internal void CheckArgument(string method, double value)
    {
        if (method == "setVoltage" && value > Voltage || method == "setCurrent" && value > Current)
            throw new InvalidDataException($"{Role} 的设定超出已预留的 {Voltage} V / {Current} A 工作点。");
    }
}

[JsonConverter(typeof(JsonStringEnumConverter<DevicePlacement>))]
public enum DevicePlacement { Any, Same, Separate }

public sealed record DeviceRequirement(string[] Roles, bool Simultaneous, DevicePlacement Placement);

public sealed record CompositeSetup(CompositeDevice[] Models, CompositeBinding[] Bindings, DeviceRequirement[] Requirements,
    DeviceWorkPoint[] Points)
{
    internal static readonly CompositeSetup Empty = new([],[],[],[]);
    internal CompositeBinding? Find(string role) => Bindings.FirstOrDefault(r => r.Role == role);
    internal DeviceWorkPoint? Point(string role) => Points.FirstOrDefault(p=>p.Role==role);
    internal CompositeDevice Device(CompositeBinding binding) => Models.Single(m => m.Model == binding.Model);

    internal void Validate(VisualProject project)
    {
        if (Models is not { Length: <= 16 } || Models.Any(m => m == null) ||
            Models.DistinctBy(m => m.Model).Count() != Models.Length ||
            Points is not { Length: <= 32 } || Points.Any(p=>p==null || string.IsNullOrEmpty(p.Role)) ||
            Points.DistinctBy(p=>p.Role).Count()!=Points.Length ||
            Bindings is not { Length: <= 32 } || Bindings.Any(b => b == null || string.IsNullOrEmpty(b.Role)) ||
            Bindings.DistinctBy(b => b.Role).Count() != Bindings.Length || Requirements is not { Length: <= 64 })
            throw new InvalidDataException("复合型号、绑定或环境需求无效。");
        foreach (var model in Models)
        {
            model.Validate();
            DeviceHost.Current.CheckComposite(model);
        }
        var roles = (project.DeviceRoles ?? []).ToDictionary(r => r.Id);
        var ops = project.Program?.Expand().Operations;
        var disabled = project.DisabledSteps();
        foreach (var b in Bindings)
        {
            if (!roles.TryGetValue(b.Role, out var role) || !Models.Any(m => m.Model == b.Model) ||
                !DeviceFamily.ValidId(b.Instrument) || !DeviceFamily.ValidId(b.Port) || Point(b.Role)==null)
                throw new InvalidDataException($"复合设备 {b.Role} 的角色、型号、资源名、端口或工作点无效。");
            var function = DeviceHost.Current.CompositeFunction(role.Driver);
            var model = Device(b);
            if (!model.Port(b.Port).Functions.Contains(function))
                throw new InvalidDataException($"{b.Role} · {b.Model} / {b.Port} 未提供 {role.Driver.Domain.Title}。");
        }
        foreach (var point in Points)
        {
            if (!roles.TryGetValue(point.Role,out var role) || !double.IsFinite(point.Voltage) || !double.IsFinite(point.Current))
                throw new InvalidDataException("工作点缺少有效角色、电压或电流。");
            var function = DeviceHost.Current.CompositeFunction(role.Driver);
            if (function == "monitor" ? point.Voltage != 0 || point.Current != 0 :
                point.Voltage <= 0 || point.Current <= 0 || point.Voltage > (function == "ac" ? 250 : 30) || point.Current > 5)
                throw new InvalidDataException($"{point.Role} 的工作点超出仿真器能力。");
            foreach (var block in project.Blocks.Where(n => n.Kind == BlockKind.Device && n.Device == point.Role && !disabled.Contains(n.Id)))
                if (block.Input == "" && ops?[block.Id].Step?.Expression is not { Length: > 0 })
                    point.CheckArgument(block.Action!.Method, block.Value);
        }
        foreach (var r in Requirements)
        {
            if (r?.Roles is not { Length: >= 2 and <= 32 } || !Enum.IsDefined(r.Placement) ||
                r.Roles.Any(id => string.IsNullOrEmpty(id) || !roles.ContainsKey(id)) ||
                r.Roles.Distinct().Count() != r.Roles.Length || !r.Simultaneous && r.Placement == DevicePlacement.Any)
                throw new InvalidDataException("设备需求须指定不同的已定义角色及使用关系。");
        }
    }

    internal bool Pending(DeviceRequirement group) =>
        group.Placement==DevicePlacement.Same && group.Roles.Any(role=>Find(role)==null);

    // A partially bound group is useful while editing, but a proposed port must
    // leave at least one solution for its unbound simultaneous peers. Enumerate
    // sets per port, not permutations of roles with the same function.
    private static bool Fits(CompositeDevice model, DeviceUsage[] fixedUses, DeviceUsage[] remaining)
    {
        if (remaining.Length==0) return true;
        if (fixedUses.Sum(u=>u.Watts)+remaining.Sum(u=>u.Watts)>model.PowerLimitW) return false;
        var keys=remaining.Select(u=>u.Function).Distinct().ToArray();
        var need=keys.Select(key=>remaining.Count(u=>u.Function==key)).ToArray();
        var ports=model.Ports.Where(p=>model.IndependentPorts || fixedUses.All(u=>u.Port==p.Id)).ToArray();
        var failed=new HashSet<(int Port,string Need)>();
        bool Place(int index)
        {
            if (need.All(n=>n==0)) return true;
            if (index==ports.Length || need.Any(n=>n>ports.Length-index)) return false;
            if (!failed.Add((index,string.Join(",",need)))) return false;
            var port=ports[index];
            var held=fixedUses.Where(u=>u.Port==port.Id).Select(u=>u.Function).ToArray();
            foreach (var row in port.Normalize().AllowTogether)
            {
                if (!held.All(row.Contains)) continue;
                var offer=Enumerable.Range(0,keys.Length)
                    .Where(i=>need[i]>0 && row.Contains(keys[i]) && !held.Contains(keys[i])).ToArray();
                foreach(int i in offer) --need[i];
                if (model.IndependentPorts ? Place(index+1) : need.All(n=>n==0)) return true;
                foreach(int i in offer) ++need[i];
            }
            return !model.IndependentPorts && Place(index+1);
        }
        return Place(0);
    }

    internal void CheckStation(VisualProject project, StationPlan plan, string station, bool editing)
    {
        InstrumentPort Port(string role) => plan.Port(station, role) ??
            throw new InvalidDataException($"工位 {station} 缺少 {role} 的接线。");
        var roles = project.DeviceRoles!.ToDictionary(r => r.Id);
        foreach (var r in Requirements)
        {
            bool pending = Pending(r);
            if (pending && !editing)
                throw new InvalidDataException($"工位 {station} · {string.Join("、",r.Roles)} 要求同机，请先在组合设备中完成角色绑定。");
            int devices = r.Roles.Where(role=>!pending || Find(role)!=null).Select(role => Port(role).Resource)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count();
            if (r.Placement == DevicePlacement.Same && devices > 1 ||
                r.Placement == DevicePlacement.Separate && devices != r.Roles.Length)
                throw new InvalidDataException($"工位 {station} · {string.Join("、", r.Roles)} 必须" +
                    (r.Placement == DevicePlacement.Same ? "同机。" : "使用不同的仪器。"));
        }

        var segmented = project.Program?.Environment.Segmented == true;
        HashSet<string>[] phases=[];
        if (segmented)
        {
            var operations=project.Program!.Expand().Operations;
            var disabled=project.DisabledSteps();
            phases=project.Blocks.Where(b=>b.Kind==BlockKind.Device && !disabled.Contains(b.Id))
                .GroupBy(b=>(operations[b.Id].Call?.Node.Id,operations[b.Id].Scope))
                .Select(g=>g.Select(b=>b.Device).ToHashSet()).ToArray();
            var rules = project.Program!.Environment.Resources;
            foreach (var phase in phases)
            {
                var groups = rules.Where(r => r.Group.Length > 0 && phase.Contains(r.Role)).Select(r => r.Group).ToHashSet();
                phase.UnionWith(rules.Where(r => groups.Contains(r.Group)).Select(r => r.Role));
            }
        }
        foreach (var group in Bindings.GroupBy(b => Port(b.Role).Resource, StringComparer.OrdinalIgnoreCase))
        {
            var model = Device(group.First());
            var usage = new Dictionary<string,DeviceUsage>();
            foreach (var b in group)
            {
                if (b.Model != model.Model) throw new InvalidDataException($"{group.Key} 不能绑定多个型号。");
                string function = DeviceHost.Current.CompositeFunction(roles[b.Role].Driver);
                var port = Port(b.Role);
                var point = Point(b.Role)!;
                var request = new DeviceUsage(port.Channel, function, function == "dc" ? point.Voltage * point.Current : 0);
                if (model.Conflict([request]) is { } error) throw new InvalidDataException($"{station} · {group.Key} / {b.Role} · {error}");
                usage.Add(b.Role, request);
            }
            var members=usage.Keys.ToHashSet();
            var pending=new Dictionary<string,DeviceUsage>();
            if (editing && Requirements.Any(Pending))
            {
                int before;
                do
                {
                    before=members.Count;
                    foreach(var r in Requirements.Where(r=>r.Placement==DevicePlacement.Same && r.Roles.Any(members.Contains)))
                        members.UnionWith(r.Roles);
                } while(before!=members.Count);
                foreach(var id in members.Except(usage.Keys))
                {
                    if (Find(id)!=null) throw new InvalidDataException($"{id} 必须与 {group.Key} 同机。");
                    string function=DeviceHost.Current.CompositeFunction(roles[id].Driver);
                    var point=Point(id);
                    pending[id]=new("",function,function=="dc" && point!=null ? point.Voltage*point.Current : 0);
                    if (!model.Ports.Any(p=>p.Functions.Contains(function)))
                        throw new InvalidDataException($"{model.Model} 未提供同机角色 {id} 所需的{roles[id].Driver.Domain.Title}。");
                }
            }
            void CheckSet(IEnumerable<string> keys)
            {
                var selected = keys.Where(members.Contains).Distinct().ToArray();
                var fixedUses = selected.Where(usage.ContainsKey).Select(k=>usage[k]).ToArray();
                if (model.Conflict(fixedUses) is { } error)
                    throw new InvalidDataException($"{station} · {group.Key} / {string.Join("、",selected)} · {error}");
                if (pending.Count!=0 && !Fits(model,fixedUses,selected.Where(pending.ContainsKey).Select(k=>pending[k]).ToArray()))
                    throw new InvalidDataException($"{model.Model} 无法同时满足 {string.Join("、",selected)} 的端口组合和功率需求。");
            }
            foreach (var r in Requirements.Where(r => r.Simultaneous)) CheckSet(r.Roles);
            if (!segmented) { CheckSet(members); continue; }
            // Commands in one item or scope hold their outputs through verified release.
            // Track each port across intervening scopes on unrelated ports.
            var history = new CompositeHistory(model);
            foreach (var phase in phases)
            {
                CheckSet(phase);
                var uses = phase.Where(usage.ContainsKey).Select(id => usage[id]).ToArray();
                foreach (var to in uses)
                    if (history.Conflict(to) is { } error)
                        throw new InvalidDataException($"{station} · {group.Key} · {error}");
                history.Released(uses);
            }
        }
    }
}

// A passive observation cannot erase the previous output mode. A new job on an
// already open session must check the real predecessor, even across stations.
internal sealed class CompositeHistory(CompositeDevice model)
{
    private readonly Dictionary<string,DeviceUsage[]> _last = [];
    private string Key(DeviceUsage use) => model.IndependentPorts ? use.Port : "*";

    internal string? Conflict(DeviceUsage to)
    {
        foreach (var from in _last.GetValueOrDefault(Key(to)) ?? [])
        {
            if (from.Port==to.Port && (from.Function=="monitor" || to.Function=="monitor") &&
                model.Port(to.Port).Allows([from.Function,to.Function])) continue;
            if (model.Handoff(from,to) is { } error) return error;
        }
        return null;
    }

    internal void Released(IEnumerable<DeviceUsage> uses)
    {
        foreach (var group in uses.GroupBy(Key))
        {
            var active = group.Where(u => u.Function != "monitor").ToArray();
            if (active.Length != 0) _last[group.Key] = active;
            else _last.TryAdd(group.Key,[..group]);
        }
    }
}

/// <summary>One physical catalog entry, with a frozen method table preserving each original signature.</summary>
internal sealed class CompositeContract : ITestEngineExtension
{
    internal static string Export(string port, string function, string method) => $"{port}_{function}_{method}";
    internal readonly CompositeDevice Model;
    internal readonly TestDeviceInterface Contract;
    internal readonly string CapabilitiesDigest;
    private readonly Lazy<(string Source,string Digest)> _driver;
    internal string Source => _driver.Value.Source;
    internal string DriverDigest => _driver.Value.Digest;
    internal readonly Dictionary<string,(string Port,string Function,string Method)> Table = [];
    internal readonly DeviceDomain[] Domains;
    public TestExtensionId Identity => new("ate.composite." + Model.Model, 1);

    internal CompositeContract(CompositeDevice model)
    {
        Model = model;
        CapabilitiesDigest=Scripts.PluginPackage.Hash(model);
        _driver=new(()=>
        {
            var source=DeviceHost.Current.CompositeSource(this);
            return (source,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(source))));
        });
        List<TestDeviceMethod> methods = [];
        var domains = new Dictionary<string, DeviceDomain>();
        foreach (var port in model.Ports)
        foreach (var key in port.Functions)
        {
            var domain = DeviceHost.Current.CompositeDomain(key);
            domains[key] = domain;
            foreach (var method in domain.Contract.Methods)
            {
                var export = Export(port.Id,key,method.Name);
                Table.Add(export,(port.Id,key,method.Name));
                methods.Add(method with { Name = export });
            }
        }
        Domains = [..domains.Values];
        Contract = new(new(Identity.Id,1), methods.AsReadOnly());
    }

    public void Register(TestExtensionBuilder builder) => builder.RegisterDeviceInterface(Contract);
}

internal sealed record CompositeEndpoint(CompositeContract Device, CompositeBinding Binding, string Function)
{
    internal string Method(string method) => CompositeContract.Export(Binding.Port,Function,method);
}
