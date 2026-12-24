using Ate.Scripts;
using Ate.DeviceSdk;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Devices;

internal sealed record DeviceExcitation(string Role, string? Model, int Slot, PeriodicWave? Wave,
    bool Enabled, double Hz, double Peak, bool HasSlots)
{
    internal double Sample(int microseconds, bool ac)
    {
        if (!Enabled) return 0;
        double cycles = Hz * microseconds / 1_000_000;
        return Peak * (Wave == null ? Math.Sin(Math.Tau * cycles) : Wave.Sample(cycles) - (ac ? Wave.Mean : 0));
    }
}

internal sealed record BoundDevice(string Station, string Role, string Id, string Resource, DeviceDriver Driver, SimulationLink Link)
{
    internal PeriodicWave[]? Waveforms { get; init; }
    internal CompositeEndpoint? Composite { get; init; }
    internal DeviceWorkPoint? Point { get; init; }
}

// Each preparation freezes a host-approved selection. Only OpenAsync may start reserving resources.
internal sealed class DeviceExecution : IAsyncDisposable
{
    private readonly List<VirtualLease> _leases = [];
    private readonly BoundDevice[] _bindings;
    private readonly Dictionary<(string Station, string Role), BoundDevice> _map;
    private readonly ILocalEquipment? _local;
    private IDeviceBatch? _batch;
    private bool _borrowed;
    internal ITestEngineExtension[] Providers => _batch?.Providers ?? [];

    private DeviceExecution(BoundDevice[] bindings, ILocalEquipment? local)
    {
        _local = local;
        _bindings = bindings;
        _map = bindings.ToDictionary(b => (b.Station, b.Role));
    }

    internal static TestRegistry Registry(VisualProject project, ITestEngineExtension[] providers)
    {
        if (project.DeviceRoles == null) return new TestRegistry();
        var composites = (project.Composition?.Models ?? []).Select(m => new CompositeContract(m)).ToArray();
        var extensions = project.DeviceRoles.Select(r => r.Driver.Domain.Extension)
            .Concat(composites.SelectMany(c => c.Domains).Select(d => d.Extension))
            .DistinctBy(e => e.Identity);
        return TestRegistry.Create([..extensions, ..composites, ..providers]);
    }

    internal static BoundDevice[] Bind(VisualProject project, StationPlan plan, IEnumerable<string> stations)
    {
        var result = new List<BoundDevice>();
        var assigned = new Dictionary<string, BoundDevice>(StringComparer.OrdinalIgnoreCase);
        var contracts = (project.Composition?.Models ?? []).ToDictionary(m => m.Model, m => new CompositeContract(m));
        var checkedModels = new HashSet<(string Role, string? Model)>();
        var checkedLinks = new Dictionary<(string Role, SimulationLink Link), int>();
        var roles = project.DeviceRoles!.Select(r => r.Id).ToHashSet();
        var legacy = plan.Roles.Where(r => !roles.Contains(r.Id))
            .SelectMany(r => plan.Ids.Select(id => plan.Port(id, r.Id)?.Resource))
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string station in stations)
        foreach (var role in project.DeviceRoles!)
        {
            var port = plan.Port(station, role.Id) ?? throw new InvalidDataException($"工位 {station} 没有绑定设备 {role.Id}。");
            var domain=role.Driver.Domain;
            var binding = project.Composition?.Find(role.Id);
            var endpoint = binding == null ? null : new CompositeEndpoint(contracts[binding.Model],
                binding with { Port = port.Channel }, DeviceHost.Current.CompositeFunction(role.Driver));
            var link = port.Connection ?? role.Link;
            try
            {
                if (!checkedLinks.TryGetValue((role.Id, link), out var channels))
                {
                    if (project.Program?.Environment is { Segmented: true } environment)
                    {
                        var rule = environment.Resources.SingleOrDefault(r => r.Role == role.Id)
                            ?? throw new InvalidDataException("缺少设备分时策略。");
                        channels = domain.RequireLease(role.Driver, link, rule.Lifetime,
                            project.Blocks.Where(b => b.Kind == BlockKind.Device && b.Device == role.Id)).IndependentChannels;
                    }
                    else domain.Check(link);
                    checkedLinks.Add((role.Id, link), channels);
                }
                if (legacy.Contains(port.Resource) || (port.Access == InstrumentAccess.Channels
                    ? channels == 0 || port.Capacity > channels : port.Capacity > 1))
                    throw new InvalidDataException($"设备 {port.Resource} 未核准通道模式，或与其他仪器冲突。");
                if (checkedModels.Add((role.Id, link.Model)))
                    DeviceSelection.CheckSteps(project, role, link);
            }
            catch (InvalidDataException e)
            {
                throw new InvalidDataException($"工位 {station} · {role.Id} · {link.Model}  {e.Message}", e);
            }
            assigned.TryGetValue(port.Resource, out var prior);
            if (prior != null && (prior.Link != link || prior.Composite?.Device != endpoint?.Device ||
                endpoint == null && (prior.Role != role.Id || prior.Driver != role.Driver)))
                throw new InvalidDataException($"资源 {port.Resource} 的角色、驱动或通信绑定冲突。");
            var device = new BoundDevice(station, role.Id, prior?.Id ?? "sim." + assigned.Count, prior?.Resource ?? port.Resource, role.Driver, link)
                { Waveforms = role.Waveforms, Composite = endpoint, Point = project.Composition?.Point(role.Id) };
            if (prior == null) assigned.Add(port.Resource,device);
            result.Add(device);
        }
        return [..result];
    }

    internal static DeviceExecution Prepare(VisualProject project, StationPlan plan, StationInput[] stations, ExecutionSelection? selection = null)
    {
        selection?.Validate(project);
        if (selection?.Local != null && stations.Length != 1) throw new InvalidDataException("实测请仅选择一个本机工位。");
        var roles = project.DeviceRoles!;
        var disabled = project.DisabledSteps();
        if (selection != null) disabled.UnionWith(selection.Skipped);
        var active = project.Blocks.Where(b => b.Kind == BlockKind.Device && !disabled.Contains(b.Id))
            .Select(b => b.Device).ToHashSet();
        var bindings = Bind(project, plan, project.Program?.Environment.Segmented==true ? plan.Ids : stations.Select(s => s.Id))
            .Where(b => active.Contains(b.Role)).ToArray();
        DeviceHost.Current.CheckBindings(roles, active, project.Composition);
        var required = selection is { Partial:true } ? roles.Where(r => active.Contains(r.Id)) : roles;
        DeviceHost.Current.Authorize(required.Select(r => r.Driver).Distinct().ToArray(), project.Program?.Environment.Segmented == true);
        return new(bindings, selection?.Local);
    }

    internal async Task OpenAsync(CancellationToken token, EnvironmentSession? environment=null)
    {
        // Segmented mode is reserved by the environment for its whole lifetime.
        // Per-operation and per-item grants come from that environment, including across batches.
        if (environment==null)
            foreach (var device in _bindings.DistinctBy(d => d.Id).OrderBy(d => d.Resource, StringComparer.OrdinalIgnoreCase))
                _leases.Add(await VirtualLease.EnterAsync(device.Resource, token).ConfigureAwait(false));
        token.ThrowIfCancellationRequested();
        _borrowed = environment!=null;
        _batch = _local != null ? _local.Prepare(_bindings) : environment?.Devices(_bindings) ?? DeviceHost.Current.Prepare(_bindings);
    }

    internal Task ConnectAsync(TestEngineHost host, CancellationToken token, StationInput[] stations) =>
        _batch!.ConnectAsync(host, token, stations.Select(s=>s.Id).ToHashSet());

    internal Func<CancellationToken, Task<string>>? Restoration(string station, Block block)
    {
        var device = _map[(station, block.Device)];
        var grant = device.Driver.Domain.Leases(device.Driver, device.Link)
            ?? throw new InvalidDataException("分时交接声明缺失。");
        if (device.Composite != null)
            return async token =>
            {
                await _batch!.RestoreAsync(device, grant, token).ConfigureAwait(false);
                return "组合设备全部输出已关闭并复位";
            };
        if (grant.Output==null && !grant.Restore.Any(r => r.Write == block.Action!.Method)) return null;
        return async token =>
        {
            await _batch!.RestoreAsync(device, grant, token).ConfigureAwait(false);
            var result=grant.Restore.Select(r => FormattableString.Invariant($"{r.Read}={r.Initial:R}"));
            if (grant.Output is {} output) result=result.Prepend(output.Status+"=OFF");
            return string.Join("、",result);
        };
    }

    internal TestDeviceRole[] Station(string station) =>
        _bindings.Where(b => b.Station == station).Select(b => new TestDeviceRole(b.Role, b.Id)).ToArray();

    internal static IEnumerable<TestParameter> Evidence(DevicePrimitive primitive)
    {
        TestParameter[] common =
        [
            new("driver", TestValueKind.Text, false), new("driverDigest", TestValueKind.Text, false),
            new("transport", TestValueKind.Text, false), new("method", TestValueKind.Text, false),
            new("identity", TestValueKind.Text, false), new("deviceInput", TestValueKind.Number, false)
        ];
        foreach (var parameter in common) yield return parameter;
        if (primitive.Form != null)
            yield return new("deviceArguments", TestValueKind.Record, false, Members:primitive.Method.Inputs);
        if (primitive.Acquisition == null && primitive.Method.Outputs.Count != 0)
            yield return new("deviceReading", TestValueKind.Record, false, Members:primitive.Method.Outputs);
    }

    internal async Task<DeviceResult> InvokeAsync(TestStepContext context, Block block, double argument,
        HashSet<string> protectedRoles, Dictionary<string, TestValue> evidence, CancellationToken token, Func<bool>? normalExit = null)
    {
        var device = _map[(context.Invocation.StationId, block.Device)];
        var domain = device.Driver.Domain;
        var primitive = domain.Resolve(block.Action);
        var endpoint = device.Composite;
        var inputs = primitive.Arguments(argument, block.Settings);
        var model = domain.Capabilities(device.Link);
        model?.Check(primitive.Method.Name, primitive.Input == null ? null : argument);
        if (primitive.Input != null) evidence["deviceInput"] = TestValue.Numeric(argument);
        if (block.Settings != null) evidence["deviceArguments"] = block.Settings;
        // Segmented programs register protection with the environment before entering this method.
        // Whole-run protection keeps using the engine callback.
        if (!_borrowed && primitive.Protect && protectedRoles.Add(block.Device))
        {
            async Task Cleanup(TestStepContext cleanup, CancellationToken ct)
            {
                if (domain.FinishOutputs is { } finish)
                {
                    await finish(block.Device, cleanup, normalExit?.Invoke() == true, ct);
                    return;
                }
                if (endpoint == null) { await domain.Cleanup!(block.Device, cleanup, ct); return; }
                var output = domain.Leases(device.Driver,device.Link)!.Output!;
                await cleanup.DeviceAsync(block.Device, endpoint.Method(output.Disable), cancellationToken:ct);
                var state = await cleanup.DeviceAsync(block.Device, endpoint.Method(output.Status), cancellationToken:ct);
                var fields = state.TryGetValue("reading", out var reading) ? reading.Fields : state;
                if (fields["enabled"].Boolean || fields.TryGetValue("current",out var current) && current.Number!=0)
                    throw new TestStepException("OutputStillEnabled","复合设备未确认关断。",stateKnown:false);
            }
            await context.RegisterCleanupAsync("safe-" + device.Id + (endpoint == null ? "" : "-" + block.Device),
                Cleanup, maximumDeviceOperations:2);
        }
        var binding = context.DeviceBinding(block.Device);
        _batch!.Select(device);
        var method = endpoint?.Method(primitive.Method.Name) ?? primitive.Method.Name;
        var values = await context.DeviceAsync(block.Device, method, inputs, token);
        if (endpoint != null)
        {
            evidence["deviceModel"] = TestValue.String(endpoint.Device.Model.Model);
            evidence["capabilitiesDigest"] = TestValue.String(endpoint.Device.CapabilitiesDigest);
            evidence["compositeDriverDigest"] = TestValue.String(endpoint.Device.DriverDigest);
            evidence["compositeMethod"] = TestValue.String(method);
        }
        evidence["driver"] = TestValue.String(device.Driver.Id + "@" + device.Driver.Version);
        evidence["driverDigest"] = TestValue.String(device.Driver.Digest);
        evidence["identity"] = TestValue.String(binding.PhysicalId);
        evidence["transport"] = TestValue.String(_local?.Transport(device) ?? device.Link.Transport);
        evidence["method"] = TestValue.String(primitive.Method.Name);
        if (primitive.Acquisition == null && values.Count > 0)
            evidence["deviceReading"] = TestValue.Record(values);
        DeviceEvidence.Record(evidence, model, primitive.WaveSlot || primitive.Acquisition != null
            ? _batch.Excitation(device) : null);
        if (primitive.Result.Length == 0) return new(argument);
        var path = primitive.Result.Split('.');
        var value = values[path[0]];
        foreach (string part in path.Skip(1)) value = value.Fields[part];
        if (primitive.Acquisition is { } acquisition)
        {
            var spec = acquisition(block.Settings!);
            if (spec.Native) return _batch.TakeWave(device, value.Text!, spec);
            if (value.Kind != TestValueKind.Array || value.Items.Count != spec.Count ||
                value.Items.Any(v => v.Kind != TestValueKind.Number || v.Unit != primitive.Unit))
                throw new InvalidDataException("示波器采样点数或单位不符。");
            var samples = value.Items.Select(v => v.Number).ToArray();
            return new(samples.Max(Math.Abs), samples, spec);
        }
        return new(value.Kind switch
        {
            TestValueKind.Number => value.Number,
            TestValueKind.Boolean => value.Boolean ? 1 : 0,
            _ => throw new InvalidDataException("设备方法缺少可使用的测量结果。")
        });
    }

    public async ValueTask DisposeAsync()
    {
        try { if (!_borrowed && _batch != null) await _batch.DisposeAsync().ConfigureAwait(false); }
        finally
        {
            for (int i = _leases.Count - 1; i >= 0; --i) _leases[i].Dispose();
            _leases.Clear();
        }
    }
}
