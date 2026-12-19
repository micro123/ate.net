using Ate.Devices;
using Ate.Extensions;
using Ate.Power;
using Ate.Scripts;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Simulation;

/// <summary>The only composition root for simulated device projects, shared by Studio and Runner.</summary>
internal sealed class SimulationRuntime(DeviceAudience audience) : IDeviceRuntime
{
    private static readonly SimulationRuntime Studio = new(DeviceAudience.Studio), Runner = new(DeviceAudience.Runner);
    internal static void Install(bool runner = false) => DeviceHost.Install(runner ? Runner : Studio);

    private static TestDeviceMethod SourceMethod(string name) => VoltageSource.Contract.Methods.Single(m => m.Name == name);
    internal static readonly DeviceDomain Source = new("直流电压源", new PowerExtension(), VoltageSource.Contract,
        ScpiSource.Requirement, ["JavaScript", "C#"], ["tcp", "uart"],
        ["none", "identity", "late", "disconnect", "malformed", "stuckon", "lostenable"],
        [
            new("设置电压", SourceMethod(VoltageSource.SetVoltage), Default: 5, Minimum: 0, Maximum: 30, Protect: true),
            new("开启输出", SourceMethod(VoltageSource.EnableOutput), Protect: true),
            new("回读电压", SourceMethod(VoltageSource.Readback), "reading.voltage"),
            new("关闭输出", SourceMethod(VoltageSource.DisableOutput), SafeCleanup: true)
        ], async (role, context, token) =>
        {
            await context.DeviceAsync(role, VoltageSource.DisableOutput, cancellationToken: token);
            var values = await context.DeviceAsync(role, VoltageSource.Readback, cancellationToken: token);
            if (values["reading"].Fields["enabled"].Boolean)
                throw new TestStepException("OutputStillEnabled", "电压源未确认关闭输出。", stateKnown: false);
        });

    internal static readonly DeviceDomain[] Domains = [Source];

    public DeviceDomain Describe(TestContractId id) => Domains.SingleOrDefault(d => d.Contract.Identity == id)
        ?? throw new InvalidDataException($"本机未提供设备接口 {id.Id} v{id.Version}。");

    internal static DeviceDriver Driver(DeviceDomain domain, string language, string? source = null,
        string? id = null, string version = "1.0.0")
    {
        var name = domain == Source ? "source" : throw new InvalidDataException("未知驱动模板。");
        var template = language == "C#" ? "" : BuiltInDriver.Read(name).ReplaceLineEndings("\n");
        var code = language == "C#" ? "" : source?.ReplaceLineEndings("\n") ?? template;
        id ??= (language == "C#" ? "managed-" : code == template ? "sim-" : "custom-") + name;
        return new DeviceDriver(id, version, language, domain.Extension.Identity, domain.Contract.Identity,
            domain.Service, code, "").Seal();
    }

    public void Authorize(IReadOnlyList<DeviceDriver> drivers)
    {
        var catalog = DeviceExtensionStore.Local.Read();
        foreach (var driver in drivers) catalog.Authorize(driver, audience);
    }

    public IDeviceBatch Prepare(IReadOnlyList<BoundDevice> devices) => new SimulationBatch(devices);

    internal static VisualProject FromBench(BenchSettings bench, string name = "SourceCheck")
    {
        bench.Validate();
        var role = new DeviceRole(bench.Device, Driver(Source, bench.Driver, bench.Source),
            new(bench.Transport, bench.TimeoutMs, bench.Baud, bench.Terminator));
        var methods = Source.Primitives;
        return new VisualProject(name, [
            methods[0].Block("set", role.Id) with { Value = bench.Voltage },
            methods[1].Block("on", role.Id),
            methods[2].Block("read", role.Id),
            new("check", BlockKind.Check, "电压精度", Input: "read", Unit: "V", Spec: "电压范围"),
            methods[3].Block("off", role.Id)
        ], 3)
        {
            DeviceRoles = [role], FaultStation = "",
            Operator = OperatorPlan.Default with { Caption = "模拟电源精度测试", StartLabel = "启动测试" },
            Specs = [new("电压范围", "V", bench.Voltage - bench.Tolerance, bench.Voltage + bench.Tolerance)]
        };
    }
}

// Provider registration has no side effects. Every station sharing a resource uses the same catalog device.
internal sealed class SimulationBatch : IDeviceBatch, ITestEngineExtension
{
    private readonly BoundDevice[] _unique;
    private readonly List<IAsyncDisposable> _instruments = [];
    public TestExtensionId Identity => new("ate.simulation", 1);
    public ITestEngineExtension[] Providers => [this];

    internal SimulationBatch(IReadOnlyList<BoundDevice> devices) => _unique = devices.DistinctBy(d => d.Id).ToArray();

    public void Register(TestExtensionBuilder builder)
    {
        foreach (var device in _unique)
        {
            var domain = DeviceHost.Current.Describe(device.Driver.Interface);
            builder.ImplementDeviceInterface(device.Id, 1, domain.Contract.Identity,
                domain.Contract.Methods.Select(m => m.Name), contract => new Provider(this, device, contract));
        }
    }

    public async Task ConnectAsync(TestEngineHost host, CancellationToken token)
    {
        foreach (var device in _unique)
        {
            token.ThrowIfCancellationRequested();
            host.Devices.Add(new(device.Id, device.Id, 1, new Dictionary<string, TestValue>()));
            await host.Devices.ConnectAsync(device.Id, token).ConfigureAwait(false);
        }
    }

    private sealed class Provider(SimulationBatch batch, BoundDevice device, TestDeviceInterface contract) : ITestDeviceProvider
    {
        public Task<ITestDeviceSession> OpenAsync(TestDeviceDefinition definition, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var link = device.Link;
            var driver = device.Driver;
            if (definition.Id != device.Id || definition.Configuration.Count != 0 || driver.Interface != contract.Identity)
                throw new InvalidDataException("设备身份或配置与冻结的工位不一致。");
            if (driver.Interface != VoltageSource.Contract.Identity) throw new InvalidDataException("未知模拟设备。");
            var instrument = new SimulatedSource(link.Transport == "tcp", link.TimeoutMs, link.Baud, link.Terminator)
                { Fault = Enum.Parse<SourceFault>(link.Fault, ignoreCase: true) };
            batch._instruments.Add(instrument);
            var plan = BuiltInDriver.Bind(instrument.Profile, ScpiSource.Requirement);
            ScpiSource Create(ITestServiceResolver services) => new(services, instrument.Id, _ => { });
            if (driver.Language == "C#") return new ManagedScpiSource(plan, Create).OpenAsync(definition, token);
            var plugins = BuiltInDriver.Create("source", driver.Source, contract, ScpiSource.Requirement, driver.Id, driver.Version);
            var extension = new ScriptDeviceExtension(plugins, driver.Id, driver.Interface, new(plugins, driver.Id, plan, Create));
            return extension.CreateProvider(contract).OpenAsync(definition, token);
        }
    }

    public async ValueTask DisposeAsync()
    {
        List<Exception> failures = [];
        for (int i = _instruments.Count - 1; i >= 0; i--)
        {
            try { await _instruments[i].DisposeAsync().ConfigureAwait(false); }
            catch (Exception error) { failures.Add(error); }
        }
        _instruments.Clear();
        if (failures.Count != 0) throw new AggregateException(failures);
    }
}
