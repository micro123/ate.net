using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ate.Components;
using Ate.Devices;
using Ate.DeviceSdk;
using Ate.Scripts;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate;

[JsonConverter(typeof(JsonStringEnumConverter<StationMode>))]
public enum StationMode { Batch, Independent }

[JsonConverter(typeof(JsonStringEnumConverter<InstrumentAccess>))]
public enum InstrumentAccess { Exclusive, Channels }

// Roles belong to the program. The physical endpoint and the wiring belong to a particular bench.
public sealed record InstrumentMapping(string Role, string Resource, InstrumentAccess Access, int Capacity,
    Dictionary<string, int> Ports)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SimulationLink? Connection { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CompositePort { get; init; }
}

public sealed record StationProfile(string[] Stations, StationMode Mode, int MaxParallel, InstrumentMapping[] Mappings,
    int Schema = 1)
{
    private static readonly JsonSerializerOptions Format = new(RunPackage.Strict) { WriteIndented = true };
    private const int MaximumBytes = 2_000_000;
    public const int Maximum = 256;
    internal static int RequiredSchema(InstrumentMapping[]? mappings) =>
        mappings?.Any(m => m?.CompositePort != null) == true ? 4 :
        mappings?.Any(m => m?.Connection?.Model != null) == true ? 3 :
        mappings?.Any(m => m?.Connection != null) == true ? 2 : 1;

    // A station ID is also used as a portable report directory name.
    public static bool ValidId(string? id) => id is { Length: > 0 and <= 24 } &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') &&
        id.ToUpperInvariant() is not ("CON" or "PRN" or "AUX" or "NUL") &&
        !(id.Length == 4 && id[3] is >= '1' and <= '9' && id[..3].ToUpperInvariant() is "COM" or "LPT");

    internal static string[] Legacy(string order) => order.Select(c => c.ToString()).ToArray();

    public void Validate()
    {
        if (Schema != RequiredSchema(Mappings) || !Enum.IsDefined(Mode) || Stations is not { Length: >= 1 and <= Maximum } ||
            Stations.Any(s => !ValidId(s)) || Stations.Distinct(StringComparer.OrdinalIgnoreCase).Count() != Stations.Length)
            throw new InvalidDataException("工位名称必须唯一，限 1 至 24 位英文、数字、横线或下划线，最多 256 个工位。");
        if (MaxParallel < 1 || MaxParallel > Stations.Length)
            throw new InvalidDataException("并发上限须在 1 和工位数之间。");
        if (Mappings is not { Length: <= 2048 }) throw new InvalidDataException("仪器分配表无效。");
        var assigned = new HashSet<(string Role, string Station)>();
        var devices = new Dictionary<string, (InstrumentAccess, int)>(StringComparer.OrdinalIgnoreCase);
        var owners = new Dictionary<(string, int), string>();
        var stations = Stations.ToHashSet();
        foreach (var map in Mappings)
        {
            if (map == null || string.IsNullOrWhiteSpace(map.Role) || map.Role.Length > 80 ||
                string.IsNullOrWhiteSpace(map.Resource) || map.Resource.Length > 64 || map.Resource.Trim() != map.Resource ||
                map.Resource.Any(char.IsControl) || !Enum.IsDefined(map.Access) || map.Capacity is < 1 or > 4096 ||
                map.Ports is not { Count: > 0 and <= Maximum })
                throw new InvalidDataException("仪器名、访问方式或通道数无效。");
            map.Connection?.Validate();
            if (map.CompositePort != null && (!DeviceFamily.ValidId(map.CompositePort) ||
                map.Access != InstrumentAccess.Exclusive || map.Capacity != 1))
                throw new InvalidDataException($"{map.Resource} 复合端口标识或占用范围无效。");
            if (devices.TryGetValue(map.Resource, out var prior) && prior != (map.Access, map.Capacity))
                throw new InvalidDataException($"{map.Resource} 的访问方式或通道数不一致。");
            devices[map.Resource] = (map.Access, map.Capacity);
            foreach (var (station, channel) in map.Ports)
            {
                if (!stations.Contains(station) || channel < 1 || channel > map.Capacity)
                    throw new InvalidDataException($"{map.Resource} 的工位 {station} 或 CH{channel} 超出配置。");
                if (!assigned.Add((map.Role, station)))
                    throw new InvalidDataException($"{map.Role} 重复分配给工位 {station}。");
                if (map.Access != InstrumentAccess.Channels) continue;
                var key = (map.Resource.ToUpperInvariant(), channel);
                if (owners.TryGetValue(key, out string? owner) && owner != station)
                    throw new InvalidDataException($"{map.Resource} 的 CH{channel} 已分配给工位 {owner}，请改用独立通道或整机分时。");
                owners[key] = station;
            }
        }
        foreach (var role in Mappings.Select(m => m.Role).Distinct())
            foreach (var id in Stations)
                if (!assigned.Contains((role, id)))
                    throw new InvalidDataException($"{role} 缺少工位 {id} 的通道分配。");
    }

    internal byte[] Encode()
    {
        Validate();
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(this, Format);
        if (data.Length > MaximumBytes) throw new InvalidDataException("工位配置过大。");
        return data;
    }

    internal static StationProfile Decode(byte[] data)
    {
        var profile = JsonSerializer.Deserialize<StationProfile>(data, Format) ?? throw new InvalidDataException("工位配置为空。");
        profile.Validate();
        return profile;
    }

    public static StationProfile Read(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length is < 1 or > MaximumBytes) throw new InvalidDataException("工位配置大小无效。");
        var data = new byte[input.Length];
        input.ReadExactly(data);
        return Decode(data);
    }

    public void Save(string path)
    {
        byte[] bytes = Encode();
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temporary, bytes); File.Move(temporary, path, true); }
        finally { File.Delete(temporary); }
    }
}

public sealed record InstrumentRole(string Id, string Title, string Resource, string Channel)
{
    public SimulationLink? Simulation { get; init; }
    public ImmutableArray<string> Transports { get; init; } = [];
    public ImmutableArray<string> Faults { get; init; } = [];
    public ImmutableArray<(string Id, string Title)> Models { get; init; } = [];
    public ImmutableArray<string> CompositePorts { get; init; } = [];
}
internal sealed record InstrumentPort(string Resource, string Channel, InstrumentAccess Access, int Capacity = 0, SimulationLink? Connection = null)
{
    internal string? DeviceLanguage { get; init; }
    internal Instrument Bind(Instrument device) => device with
    {
        Resource = Resource,
        Channel = Channel,
        Command = Capacity > 1 ? SimDriver.ChannelCommand(device.Kind) : device.Command
    };
    internal string LeaseKey => Access == InstrumentAccess.Channels ? Resource + "\u001f" + Channel : Resource;
}

// All lookup keys, station order and archived bytes are frozen before a serial number is accepted.
public sealed class StationPlan
{
    private readonly Dictionary<(string Station, string Role), InstrumentPort> _ports = [];
    private readonly byte[]? _snapshot;
    private readonly SemaphoreSlim? _slots;
    private readonly Dictionary<string, string> _inFlight = [];
    public ImmutableArray<string> Ids { get; }
    public ImmutableArray<string> ScanOrder { get; }
    public ImmutableArray<InstrumentRole> Roles { get; }
    public bool Independent { get; }
    public int MaxParallel { get; }
    internal Action<string, Guid>? Submitted { get; set; }
    internal Action<TestInvocation, bool>? Waiting { get; set; }
    public string? Digest { get; }
    public StationProfile? Profile => _snapshot == null ? null : StationProfile.Decode(_snapshot);
    internal TestEngineOptions Options => new(MaximumStations: Ids.Length, MaximumActiveRuns: MaxParallel);

    internal static string? Role(Block block) => block.Device.Length > 0 ? block.Device :
        SimDriver.Role(block.Kind) != "" || block.Kind == BlockKind.Capture ? "#" + block.Id : null;
    private static IEnumerable<InstrumentRole> VisualRoles(VisualProject project)
    {
        foreach (var role in project.DeviceRoles ?? [])
        {
            var domain = role.Driver.Domain;
            var binding = project.Composition?.Find(role.Id);
            var model = binding == null ? null : project.Composition!.Device(binding);
            string title = role.Id + " · " + domain.Title + (model==null ? "" : " · "+model.Model);
            yield return new(role.Id, title, (binding?.Instrument ?? role.Id) + "-{station}", binding?.Port ?? "CH1")
                { Simulation = role.Link, Transports = [..domain.Transports], Faults = [..domain.Faults],
                    CompositePorts = model == null ? [] : [..model.Ports.Select(p => p.Id)],
                    Models = domain.Family == null ? [] : [..domain.Family.Models.Select(m => (m.Id, m.Title))] };
        }
        var devices = project.Devices.ToDictionary(d => d.Id);
        foreach (var b in project.Blocks.Where(b => b.Kind != BlockKind.Device && Role(b) != null).DistinctBy(b => (b.Device, Role(b))))
        {
            if (b.Device != "")
            {
                var d = devices[b.Device];
                yield return new(d.Id, d.Id + " · " + d.Kind, d.Resource, d.Channel);
            }
            else yield return new(Role(b)!, b.Title + " · " + b.Id, "", "");
        }
    }

    public static StationPlan For(VisualProject project, StationProfile? profile = null) =>
        new(project.Operation, project, null, profile);

    // The Studio can store a requirement before all roles have physical bindings.
    // The public factory and both Runner hosts always require a complete plan.
    internal static StationPlan ForEditing(VisualProject project, StationProfile? profile = null) =>
        new(project.Operation,project,null,profile,editing:true);

    internal StationPlan(OperatorPlan operation, VisualProject? project, LabPlan? lab, StationProfile? profile, bool editing=false)
    {
        _snapshot = profile?.Encode();
        if (_snapshot != null)
        {
            Digest = Convert.ToHexString(SHA256.HashData(_snapshot));
            profile = StationProfile.Decode(_snapshot);
        }
        ScanOrder = [..profile?.Stations ?? StationProfile.Legacy(operation.Order)];
        Ids = profile == null ? [..ScanOrder.Order(StringComparer.Ordinal)] : ScanOrder;
        Independent = profile?.Mode == StationMode.Independent;
        MaxParallel = profile?.MaxParallel ?? Math.Min(8, Ids.Length);
        if (Independent) _slots = new(MaxParallel, MaxParallel);
        if (project != null)
        {
            if (project.HasPanel && (Ids is not ["A"] || Independent || MaxParallel != 1))
                throw new InvalidDataException("联合仿真只支持本机 A 工位整批运行。");
            if (project.HasInspectionPlan && (!Ids.SequenceEqual(StationProfile.Legacy(operation.Order).Order()) || Independent))
                throw new InvalidDataException("检测方案须保留原工位和整批执行方式。");
            foreach (var b in project.Blocks.Where(b => b.Component != null))
            {
                int expected = project.ResolveComponent(b.Component!).Stations;
                if (expected > 0 && expected != (Independent ? 1 : Ids.Length))
                    throw new InvalidDataException($"{b.Title} 要求同时配置 {expected} 个工位。");
            }
            Roles = [..VisualRoles(project)];
            if (Roles.GroupBy(r => r.Id).FirstOrDefault(g => g.Count() > 1) is { } duplicate)
                throw new InvalidDataException($"仪器 {duplicate.Key} 与未绑定的采集节点重名，请修改仪器名称。");
        }
        else
        {
            Roles = lab == null ? [new("bench", "虚拟台架", "bench-{station}", "virtual")] :
                [..lab.Routes.Select(r => new InstrumentRole(r.Role, r.Role + " · " + r.Driver, r.Resource, r.Channel))];
            if (profile != null && lab != null && (lab.Variables != null || lab.Sequence.Any(s => s.Bindings != null)))
                for (int i = 0; i < Ids.Length; i++) _ = new VariableFrame(lab, Ids[i], "PREVIEW-" + Ids[i], i + 1);
        }
        var roles = Roles.Select(r => r.Id).ToHashSet();
        foreach (var map in profile?.Mappings ?? [])
        {
            if (!roles.Contains(map.Role)) throw new InvalidDataException($"当前程序没有仪器或采集节点 {map.Role}。");
            var binding = project?.Composition?.Find(map.Role);
            if (map.CompositePort != null && binding == null)
                throw new InvalidDataException($"{map.Role} 没有绑定复合设备。");
            if (map.Connection != null && project?.DeviceRoles?.Any(r => r.Id == map.Role) != true)
                throw new InvalidDataException($"仅设备扩展角色允许覆写连接，{map.Role} 不支持。");
            foreach (var (id, channel) in map.Ports)
                _ports.Add((id, map.Role), new(map.Resource, map.CompositePort ?? binding?.Port ?? $"CH{channel}", map.Access, map.Capacity, map.Connection));
        }
        var parallel = _ports.Values.Where(p => p.Access == InstrumentAccess.Channels)
            .Select(p => p.Resource).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var role in Roles.Where(r => r.Resource != ""))
            foreach (string id in Ids)
            {
                string name = role.Resource.Replace("{station}", id);
                if (_ports.ContainsKey((id, role.Id))) continue;
                if (parallel.Contains(name)) throw new InvalidDataException($"{role.Id} 仍按整机使用 {name}，请明确分配通道。");
                _ports.Add((id, role.Id), new(name, role.Channel, InstrumentAccess.Exclusive));
            }
        if (project?.DeviceRoles != null)
        {
            if (project.Composition != null)
                foreach (var id in Ids) project.Composition.CheckStation(project, this, id, editing);
            var disabled = project.DisabledSteps();
            var active = project.Blocks.Where(b => b.Kind == BlockKind.Device && !disabled.Contains(b.Id))
                .Select(b => b.Device).ToHashSet();
            foreach (var device in DeviceExecution.Bind(project, this, Ids))
            {
                var key = (device.Station, device.Role);
                _ports[key] = _ports[key] with { DeviceLanguage = active.Contains(device.Role) ? device.Driver.Language : "" };
            }
        }
        if (project?.Program is { } program) ProgramRules.Bind(program, project, this);
    }

    internal InstrumentPort? Port(string station, string? role) =>
        role == null ? null : _ports.GetValueOrDefault((station, role));
    internal IEnumerable<InstrumentPort> Ports(IEnumerable<StationInput> inputs, IReadOnlySet<string>? roles = null)
    {
        var selected = inputs.Select(s => s.Id).ToHashSet();
        return _ports.Where(p => selected.Contains(p.Key.Station) && (roles == null || roles.Contains(p.Key.Role)) && p.Value.DeviceLanguage != "").Select(p => p.Value);
    }

    internal static StationProfile? Verify(string folder, TestRunResult run, bool decode = false)
    {
        if (run.Inputs.GetValueOrDefault("stationProfileHash")?.Text is not { } digest) return null;
        using var file = File.OpenRead(Path.Combine(folder, "stations.json"));
        if (file.Length > 2_000_000) throw new InvalidDataException("工位配置快照过大。");
        byte[] bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != digest)
            throw new InvalidDataException("工位配置快照与原始记录不符。");
        return decode ? StationProfile.Decode(bytes) : null;
    }

    internal void Save(string folder)
    {
        if (_snapshot != null) File.WriteAllBytes(Path.Combine(folder, "stations.json"), _snapshot);
    }

    // Each independent run has its own batch and engine host. Throttle them on the shared bench.
    internal async Task<BatchResult> Dispatch(StationInput input, CancellationToken token, Func<Task<BatchResult>> run)
    {
        lock (_inFlight)
        {
            if (_inFlight.Values.Contains(input.Serial, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("该序列号已在其他工位排队或运行。");
            if (!_inFlight.TryAdd(input.Id, input.Serial)) throw new InvalidOperationException("该工位正在排队或运行。");
        }
        try
        {
            await _slots!.WaitAsync(token).ConfigureAwait(false);
            try { return await run().ConfigureAwait(false); }
            finally { _slots.Release(); }
        }
        finally { lock (_inFlight) _inFlight.Remove(input.Id); }
    }

    internal void Validate(StationInput[] inputs, string prefix)
    {
        if (Independent ? inputs.Length != 1 || !Ids.Contains(inputs[0].Id) : !inputs.Select(s => s.Id).SequenceEqual(Ids))
            throw new ArgumentException(Independent ? "独立模式每次启动一个已配置工位。" : "请按配置提供完整的一批工位。");
        RunData.ValidateSerials(inputs, prefix);
    }
}
