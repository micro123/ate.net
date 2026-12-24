using System.Text;
using System.Text.Json.Serialization;
using Ate.Scripts;
using Ate.DeviceSdk;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Devices;

/// <summary>A reference to exact, host-known contracts plus a self-contained driver. No runtime authority is serialized.</summary>
public sealed record DeviceDriver(string Id, string Version, string Language, TestExtensionId Extension,
    TestContractId Interface, TestServiceRequirement? Service, string Source, string Digest)
{
    // The canonical declaration is a value, independent of which version happens to be installed.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Definition { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequestLeases { get; init; }
    internal DeviceDomain Domain => DeviceHost.Current.Describe(Interface, Definition);

    internal DeviceDriver Seal() => this with { Digest = PluginPackage.Hash(this with { Digest = "" }) };

    internal void Validate()
    {
        if (!PluginManifest.ValidId(Id) || !PluginManifest.ValidVersion(Version) || Extension == null || Interface == null ||
            Language is not ("C#" or "JavaScript") || Source == null || Encoding.UTF8.GetByteCount(Source) > 65536 ||
            (Language == "C#" ? Source.Length != 0 : string.IsNullOrWhiteSpace(Source)) || Digest != Seal().Digest)
            throw new InvalidDataException("设备驱动标识、版本、源代码或内容摘要无效。");
        var domain = Domain;
        if (RequestLeases && (Definition == null || domain.Leases(this, domain.DefaultLink) == null))
            throw new InvalidDataException("该驱动不能申请分时占用，请检查类型、恢复动作和生成的脚本。");
        if (domain.Extension.Identity != Extension || domain.Service != Service || !domain.Languages.Contains(Language))
            throw new InvalidDataException($"驱动 {Id} 的扩展、协议或接口版本与宿主不匹配。");
        if (Language == "JavaScript")
        {
            try { new Acornima.Parser().ParseScript(Source, Id + ".js", strict: true); }
            catch (Acornima.SyntaxErrorException error) { throw new InvalidDataException($"驱动 {Id} 语法错误，{error.Message}", error); }
        }
    }
}

/// <summary>Only simulated transports exist in the project format. A TCP listener always gets a new loopback port.</summary>
public sealed record SimulationLink(string Transport, int TimeoutMs = 2000, int Baud = 115200, string Terminator = "lf",
    string Fault = "none")
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; init; }

    internal void Validate()
    {
        if (Model != null && !DeviceFamily.ValidId(Model)) throw new InvalidDataException("设备型号标识无效。");
        if (Transport is not ("tcp" or "uart" or "memory") || TimeoutMs is < 100 or > 8000 ||
            Baud is < 1 or > 4_000_000 || Terminator is not ("lf" or "crlf") || string.IsNullOrEmpty(Fault))
            throw new InvalidDataException("模拟连接类型、通信时限、波特率或行结束符无效。");
    }
}

public sealed record DeviceRole(string Id, DeviceDriver Driver, SimulationLink Link)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PeriodicWave[]? Waveforms { get; init; }
}
public sealed record DeviceAction(string Method, string Result = "")
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Wave { get; init; }
}

internal sealed record DevicePrimitive(string Title, TestDeviceMethod Method, string Result = "",
    double Default = 0, double? Minimum = null, double? Maximum = null, bool Protect = false, bool SafeCleanup = false)
{
    internal DeviceForm? Form { get; init; }
    internal int? DecimalPlaces { get; init; }
    internal bool WaveSlot { get; init; }
    internal bool NativeWave { get; init; }
    internal DeviceOption[]? Options { get; init; }
    internal Func<TestValue, DeviceSampling>? Acquisition { get; init; }
    internal TestParameter? Input => Form == null ? Method.Inputs.SingleOrDefault() : null;
    internal TestParameter? Output
    {
        get
        {
            if (Result.Length == 0) return null;
            var parts = Result.Split('.');
            var port = Method.Outputs.Single(p => p.Name == parts[0]);
            foreach (var name in parts.Skip(1)) port = port.Members!.Single(p => p.Name == name);
            return port;
        }
    }
    internal string Unit => NativeWave ? "V" : (Acquisition != null ? Output?.Element : Output ?? Input)?.Unit ?? "";
    internal DeviceAction Action => new(Method.Name, Result) { Wave = Acquisition != null };
    internal IReadOnlyDictionary<string, TestValue> Arguments(double argument, TestValue? settings)
    {
        CheckValue(argument);
        if (Input == null && argument != 0) throw new InvalidDataException($"{Title} 不接受独立数值。");
        if (Form != null) return Form.Validate(settings).Fields;
        if (settings != null) throw new InvalidDataException($"{Title} 不接受结构化参数。");
        var inputs = new Dictionary<string, TestValue>();
        if (Input is { } port) inputs.Add(port.Name, TestValue.Numeric(argument, port.Unit));
        return inputs;
    }
    internal void CheckValue(double value)
    {
        if (!double.IsFinite(value) || value < Minimum || value > Maximum)
            throw new InvalidDataException($"{Title} 需要 {Minimum} 至 {Maximum} {Unit} 的有限数值。");
        if (DecimalPlaces is int digits && Math.Round(value, digits) != value)
            throw new InvalidDataException($"{Title} 最多支持 {digits} 位小数。");
        if (Options != null && !Options.Any(o => o.Value == value))
            throw new InvalidDataException($"{Title} 不支持选项 {value}。");
    }

    internal Block Block(string id, string role, string parent = "", string input = "") =>
        new(id, BlockKind.Device, Title, parent, input, Value: Default, Unit: Unit, Device: role)
            { Action = Action, Settings = Form?.Default };
}

internal sealed record DeviceDomain(string Title, ITestEngineExtension Extension, TestDeviceInterface Contract,
    TestServiceRequirement? Service, string[] Languages, string[] Transports, string[] Faults, DevicePrimitive[] Primitives,
    Func<string, TestStepContext, CancellationToken, Task>? Cleanup = null)
{
    // Never deserialize authority from a driver, project or station mapping.
    internal Func<DeviceDriver, SimulationLink, DeviceLeaseCapabilities?>? ApproveLeases { get; init; }
    internal bool ReadsOutputCircuit { get; init; }
    internal bool DrivesOutputCircuit { get; init; }
    internal Func<string, TestStepContext, bool, CancellationToken, Task>? FinishOutputs { get; init; }

    internal DeviceLeaseCapabilities? Leases(DeviceDriver driver, SimulationLink link)
    {
        Check(link);
        var grant = ApproveLeases?.Invoke(driver, link);
        if (grant == null) return null;
        grant.Validate();
        var available = Available(link);
        if ((Cleanup != null) != (grant.Output != null) || driver.Interface != Contract.Identity ||
            grant.PassiveReads.Any(name => !available.Any(p => p.Method.Name == name) ||
                available.Any(p => p.Method.Name == name && (p.Protect || p.SafeCleanup ||
                    p.Method.Inputs.Count != 0 || p.Method.Outputs.Count == 0))))
            throw new InvalidDataException($"{Title} 的分时声明与型号、方法或保护动作冲突。");
        if (grant.Output is {} state &&
            (!available.Any(p=>p.Method.Name==state.Enable && p.Protect && p.Method.Inputs.Count==0) ||
             !available.Any(p=>p.Method.Name==state.Disable && p.SafeCleanup && p.Method.Inputs.Count==0) ||
             !available.Any(p=>p.Method.Name==state.Status && p.Output!=null && p.Method.Inputs.Count==0) ||
                 new[]{state.Setpoint,state.SecondarySetpoint}.Any(name=>name!=null &&
                    !available.Any(p=>p.Method.Name==name && p.Protect && p.Input!=null))))
            throw new InvalidDataException($"{Title} 的持续输出保护动作不完整。");
        foreach (var restore in grant.Restore)
        {
            var write = available.SingleOrDefault(p => p.Method.Name == restore.Write);
            var read = available.Single(p => p.Method.Name == restore.Read);
            if (write is not { SafeCleanup:false, Input:{ } input } || write.Protect != (grant.Output!=null) ||
                write.Method.Outputs.Count != 0 || read.Output is not { } output ||
                input.Name != output.Name || input.Unit != output.Unit || write.Default != restore.Initial)
                throw new InvalidDataException($"{Title} 的恢复动作与回读字段不匹配。");
            write.CheckValue(restore.Initial);
        }
        return grant;
    }

    internal DeviceLeaseCapabilities RequireLease(DeviceDriver driver, SimulationLink link,
        ResourceLifetime lifetime, IEnumerable<Block> steps)
    {
        var grant = Leases(driver, link);
        var scope = lifetime switch
        {
            ResourceLifetime.Operation => DeviceLeaseScope.Operation,
            ResourceLifetime.Item => DeviceLeaseScope.Item,
            _ => DeviceLeaseScope.None
        };
        if (grant == null || !grant.Supports(scope))
            throw new InvalidDataException($"{driver.Id} 未获宿主核准使用该分时范围。");
        foreach (var step in steps)
        {
            var name = Resolve(step.Action).Method.Name;
            if (!grant.PassiveReads.Contains(name) && !grant.Restore.Any(r => r.Write == name) &&
                !(grant.Output is {} state && (state.Enable==name || state.Disable==name || state.Status==name ||
                    state.Setpoint==name || state.SecondarySetpoint==name)))
                throw new InvalidDataException($"{driver.Id} 的 {step.Title} 未获准分时执行。");
        }
        return grant;
    }
    internal int ReaderVersion { get; init; } = 3;
    // A new built-in can keep the existing driver file layout but need a newer Runner.
    internal int MinimumRunner { get; init; }
    internal string? Definition { get; init; }
    internal string? ContractDigest { get; init; }
    internal string? TemplateName { get; init; }
    internal string? ServiceHelp { get; init; }
    internal DeviceFamily? Family { get; init; }
    internal int MaxWaveSlot { get; init; }
    internal SimulationLink DefaultLink => new(Transports[0]) { Model = Family?.Models[0].Id };
    internal ModelCapabilities? Capabilities(SimulationLink link) =>
        Family != null ? Family.Resolve(link.Model) : link.Model == null ? null :
            throw new InvalidDataException($"{Title} 未声明型号，不能选用 {link.Model}。");
    internal DevicePrimitive[] Available(SimulationLink link)
    {
        if (Capabilities(link) is not { } selected) return Primitives;
        return Primitives.Where(p => selected.Supports(p.Method.Name)).Select(p =>
        {
            var op = selected.Require(p.Method.Name);
            return p with { Minimum = op.Minimum, Maximum = op.Maximum, Default = op.Initial ?? p.Default,
                Options = op.Options.IsDefault ? null : op.Options.ToArray() };
        }).ToArray();
    }
    internal DevicePrimitive Resolve(DeviceAction? action) =>
        Primitives.SingleOrDefault(p => p.Action == action) ??
        throw new InvalidDataException($"{Title} 缺少对应的方法或输出字段。");

    internal void Check(SimulationLink link)
    {
        link.Validate();
        Capabilities(link);
        if (!Transports.Contains(link.Transport) || !Faults.Contains(link.Fault) ||
            Definition != null && link.Terminator != "lf")
            throw new InvalidDataException($"{Title} 不支持该模拟传输或故障类型。");
    }
}

// The composition root is fixed by the application, never by a project, station profile or script.
internal interface IDeviceRuntime
{
    void CheckComposite(CompositeDevice device);
    DeviceDomain CompositeDomain(string function);
    string CompositeSource(CompositeContract api);
    string CompositeFunction(DeviceDriver driver);
    DeviceDomain Describe(TestContractId id, string? definition = null);
    void CheckBindings(IReadOnlyList<DeviceRole> roles, IReadOnlySet<string> active, CompositeSetup? composition = null);
    void Authorize(IReadOnlyList<DeviceDriver> drivers, bool segmented = false);
    IDeviceBatch Prepare(IReadOnlyList<BoundDevice> devices, EnvironmentSession? environment = null);
}

internal interface IDeviceBatch : IAsyncDisposable
{
    void CheckReservation(string station, IReadOnlySet<string> roles);
    Task RestoreAsync(BoundDevice device, DeviceLeaseCapabilities grant, CancellationToken token);
    ITestEngineExtension[] Providers { get; }
    Task ConnectAsync(TestEngineHost host, CancellationToken token, IReadOnlySet<string>? stations = null);
    void Select(BoundDevice device);
    DeviceResult TakeWave(BoundDevice device, string receipt, DeviceSampling spec) =>
        throw new InvalidDataException("当前设备不支持原始波形传输。");
    DeviceExcitation? Excitation(BoundDevice device);
}

internal static class DeviceHost
{
    private static IDeviceRuntime? _current;
    internal static IDeviceRuntime Current => _current ?? throw new InvalidDataException("宿主未加载设备运行组件。");
    internal static void Install(IDeviceRuntime runtime)
    {
        if (Interlocked.CompareExchange(ref _current, runtime, null) is { } installed && installed != runtime)
            throw new InvalidOperationException("设备运行组件已经安装。");
    }

    internal static void CheckContracts(IEnumerable<DeviceDriver> drivers)
    {
        var definitions = new Dictionary<TestContractId, string>();
        foreach (var driver in drivers.Where(d => d.Definition != null))
        {
            var digest = driver.Domain.ContractDigest!;
            if (!definitions.TryAdd(driver.Interface, digest) && definitions[driver.Interface] != digest)
                throw new InvalidDataException($"设备接口 {driver.Interface.Id} v{driver.Interface.Version} 定义冲突。请升级接口版本。");
        }
    }

    internal static void Validate(VisualProject project)
    {
        if (project.DeviceRoles == null)
        {
            if (project.Blocks.Any(b => b is { Kind: BlockKind.Device } or { Action: not null } or { Settings: not null }))
                throw new InvalidDataException("设备步骤缺少角色声明。");
            return;
        }
        if (project.DeviceRoles.Length is < 1 or > 32) throw new InvalidDataException("设备工程需要 1 至 32 个角色。");
        var roles = new Dictionary<string, DeviceRole>();
        var ids = project.Devices.Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var drivers = new Dictionary<string, DeviceDriver>();
        foreach (var role in project.DeviceRoles)
        {
            if (role?.Id is not { Length: > 0 and <= 48 } || role.Driver == null || role.Link == null ||
                role.Id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')) || !ids.Add(role.Id))
                throw new InvalidDataException("设备角色须唯一，限 1 至 48 个英文字母、数字、点、横线或下划线。");
            role.Driver.Validate();
            if (!drivers.TryAdd(role.Driver.Id, role.Driver) && drivers[role.Driver.Id] != role.Driver)
                throw new InvalidDataException($"同一驱动 {role.Driver.Id} 只能锁定一个版本及摘要。");
            role.Driver.Domain.Check(role.Link);
            roles.Add(role.Id, role);
        }
        CheckContracts(drivers.Values);
        DeviceSelection.CheckRoles(project);
        foreach (var block in project.Blocks)
        {
            if (block.Kind != BlockKind.Device)
            {
                if (block.Action != null || block.Settings != null) throw new InvalidDataException("仅设备步骤可以引用设备方法。");
                continue;
            }
            if (!roles.TryGetValue(block.Device, out var role)) throw new InvalidDataException($"{block.Title} 设备角色缺失。");
            var primitive = role.Driver.Domain.Resolve(block.Action);
            if (block.Unit != primitive.Unit || primitive.Input == null && (block.Input.Length != 0 || block.Value != 0) ||
                block.InputB != null || block.Code.Length != 0 || block.Values.Length != 0)
                throw new InvalidDataException($"{block.Title} 的输入、单位或输出不符合设备接口。");
            primitive.Arguments(block.Value, block.Settings);
        }
    }
}
