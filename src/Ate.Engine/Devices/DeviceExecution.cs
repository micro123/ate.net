using Ate.Scripts;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Devices;

internal sealed record BoundDevice(string Station, string Role, string Id, string Resource, DeviceDriver Driver, SimulationLink Link);

// Each preparation freezes a host-approved selection. Only OpenAsync may start reserving resources.
internal sealed class DeviceExecution : IAsyncDisposable
{
    private readonly List<VirtualLease> _leases = [];
    private readonly BoundDevice[] _bindings;
    private readonly Dictionary<(string Station, string Role), BoundDevice> _map;
    private IDeviceBatch? _batch;
    internal ITestEngineExtension[] Providers => _batch?.Providers ?? [];

    private DeviceExecution(BoundDevice[] bindings)
    {
        _bindings = bindings;
        _map = bindings.ToDictionary(b => (b.Station, b.Role));
    }

    internal static TestRegistry Registry(VisualProject project, ITestEngineExtension[] providers)
    {
        if (project.DeviceRoles == null) return new TestRegistry();
        var extensions = project.DeviceRoles.Select(r => DeviceHost.Current.Describe(r.Driver.Interface).Extension)
            .DistinctBy(e => e.Identity);
        return TestRegistry.Create([..extensions, ..providers]);
    }

    internal static BoundDevice[] Bind(VisualProject project, StationPlan plan, IEnumerable<string> stations)
    {
        var result = new List<BoundDevice>();
        var assigned = new Dictionary<string, BoundDevice>(StringComparer.OrdinalIgnoreCase);
        var roles = project.DeviceRoles!.Select(r => r.Id).ToHashSet();
        var legacy = plan.Roles.Where(r => !roles.Contains(r.Id))
            .SelectMany(r => plan.Ids.Select(id => plan.Port(id, r.Id)?.Resource))
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string station in stations)
        foreach (var role in project.DeviceRoles!)
        {
            var port = plan.Port(station, role.Id) ?? throw new InvalidDataException($"工位 {station} 没有绑定设备 {role.Id}。");
            if (port.Access != InstrumentAccess.Exclusive || port.Capacity > 1 || legacy.Contains(port.Resource))
                throw new InvalidDataException($"设备 {port.Resource} 只支持整机独占，不可和其他仪器共用通道。");
            var link = port.Connection ?? role.Link;
            DeviceHost.Current.Describe(role.Driver.Interface).Check(link);
            if (!assigned.TryGetValue(port.Resource, out var device))
            {
                device = new(station, role.Id, "sim." + assigned.Count, port.Resource, role.Driver, link);
                assigned.Add(port.Resource, device);
            }
            else if (device.Role != role.Id || device.Driver != role.Driver || device.Link != link)
                throw new InvalidDataException($"资源 {port.Resource} 的角色、驱动或通信绑定冲突。");
            result.Add(device with { Station = station });
        }
        return [..result];
    }

    internal static DeviceExecution Prepare(VisualProject project, StationPlan plan, StationInput[] stations)
    {
        var roles = project.DeviceRoles!;
        var disabled = project.DisabledSteps();
        var active = project.Blocks.Where(b => b.Kind == BlockKind.Device && !disabled.Contains(b.Id))
            .Select(b => b.Device).ToHashSet();
        var bindings = Bind(project, plan, stations.Select(s => s.Id)).Where(b => active.Contains(b.Role)).ToArray();
        DeviceHost.Current.CheckBindings(bindings);
        DeviceHost.Current.Authorize(roles.Select(r => r.Driver).Distinct().ToArray());
        return new(bindings);
    }

    internal async Task OpenAsync(CancellationToken token)
    {
        foreach (var device in _bindings.DistinctBy(d => d.Id).OrderBy(d => d.Resource, StringComparer.OrdinalIgnoreCase))
            _leases.Add(await VirtualLease.EnterAsync(device.Resource, token).ConfigureAwait(false));
        token.ThrowIfCancellationRequested();
        _batch = DeviceHost.Current.Prepare(_bindings);
    }

    internal Task ConnectAsync(TestEngineHost host, CancellationToken token) => _batch!.ConnectAsync(host, token);

    internal TestDeviceRole[] Station(string station) =>
        _bindings.Where(b => b.Station == station).Select(b => new TestDeviceRole(b.Role, b.Id)).ToArray();

    internal static readonly TestParameter[] Evidence =
    [
        new("driver", TestValueKind.Text, false), new("driverDigest", TestValueKind.Text, false),
        new("transport", TestValueKind.Text, false), new("method", TestValueKind.Text, false),
        new("identity", TestValueKind.Text, false), new("deviceInput", TestValueKind.Number, false)
    ];

    internal async Task<double> InvokeAsync(TestStepContext context, Block block, double argument,
        HashSet<string> protectedRoles, Dictionary<string, TestValue> evidence, CancellationToken token)
    {
        var device = _map[(context.Invocation.StationId, block.Device)];
        var domain = DeviceHost.Current.Describe(device.Driver.Interface);
        var primitive = domain.Resolve(block.Action);
        Dictionary<string, TestValue> inputs = [];
        if (primitive.Input is { } input)
        {
            primitive.CheckValue(argument);
            inputs.Add(input.Name, TestValue.Numeric(argument, input.Unit));
            evidence["deviceInput"] = TestValue.Numeric(argument);
        }
        // Device blocks are sequential. A run retains all leases through the last registered callback.
        if (primitive.Protect && protectedRoles.Add(block.Device))
            await context.RegisterCleanupAsync("safe-" + device.Id,
                (cleanup, ct) => domain.Cleanup!(block.Device, cleanup, ct), maximumDeviceOperations: 2);
        var binding = context.DeviceBinding(block.Device);
        _batch!.Select(device);
        var values = await context.DeviceAsync(block.Device, primitive.Method.Name, inputs, token);
        evidence["driver"] = TestValue.String(device.Driver.Id + "@" + device.Driver.Version);
        evidence["driverDigest"] = TestValue.String(device.Driver.Digest);
        evidence["identity"] = TestValue.String(binding.PhysicalId);
        evidence["transport"] = TestValue.String(device.Link.Transport);
        evidence["method"] = TestValue.String(primitive.Method.Name);
        if (primitive.Result.Length == 0) return argument;
        var path = primitive.Result.Split('.');
        var value = values[path[0]];
        foreach (string part in path.Skip(1)) value = value.Fields[part];
        return value.Number;
    }

    public async ValueTask DisposeAsync()
    {
        try { if (_batch != null) await _batch.DisposeAsync().ConfigureAwait(false); }
        finally
        {
            for (int i = _leases.Count - 1; i >= 0; --i) _leases[i].Dispose();
            _leases.Clear();
        }
    }
}
