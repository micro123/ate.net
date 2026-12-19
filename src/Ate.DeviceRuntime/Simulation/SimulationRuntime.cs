using Ate.Devices;
using Ate.Extensions;
using Ate.Instruments;
using Ate.Power;
using Ate.Scripts;
using Ate.Visual;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Communication;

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

    private static TestDeviceMethod LoadMethod(string name) => ElectronicLoad.Contract.Methods.Single(m => m.Name == name);
    internal static readonly DeviceDomain Load = new("电子负载", new ElectronicLoad(), ElectronicLoad.Contract,
        ScpiSource.Requirement, ["JavaScript"], ["tcp", "uart"], Source.Faults,
        [
            new("设置负载电流", LoadMethod(ElectronicLoad.Set), Default: .5, Minimum: 0, Maximum: 5, Protect:true),
            new("开启负载", LoadMethod(ElectronicLoad.Enable), Protect:true),
            new("回读负载电流", LoadMethod(ElectronicLoad.Read), "current"),
            new("关闭负载", LoadMethod(ElectronicLoad.Disable), SafeCleanup:true)
        ], async (role, context, token) =>
        {
            await context.DeviceAsync(role, ElectronicLoad.Disable, cancellationToken:token);
            var values = await context.DeviceAsync(role, ElectronicLoad.Read, cancellationToken:token);
            if (values["enabled"].Boolean || values["current"].Number != 0)
                throw new TestStepException("LoadStillEnabled", "电子负载未确认关闭。", stateKnown:false);
        });
    internal static readonly DeviceDomain Meter = new("直流万用表", new DcMultimeter(), DcMultimeter.Contract,
        ScpiSource.Requirement, ["JavaScript"], ["tcp", "uart"], ["none", "identity", "late", "disconnect", "malformed"],
        [new("测量输出电压", DcMultimeter.Contract.Methods[0], "voltage"),
            new("测量输出电流", DcMultimeter.Contract.Methods[1], "current")]);
    internal static readonly DeviceDomain Temperature = new("温度采集", new TemperatureProbe(), TemperatureProbe.Contract,
        TemperatureProbe.Requirement, ["JavaScript"], ["uart"], ["none", "crc", "short"],
        [new("读取温度", TemperatureProbe.Contract.Methods[0], "temperature")]);

    internal static readonly DeviceDomain[] Domains = [Source, Load, Meter, Temperature, ..StandardDomains.All, ..FrameDomains.All];

    internal static string Template(DeviceDomain domain) => domain == Source ? "source" : domain == Load ? "load" :
        domain == Meter ? "meter" : domain == Temperature ? "temperature" :
        domain.TemplateName ?? throw new InvalidDataException("未知驱动模板。");

    public DeviceDomain Describe(TestContractId id) => Domains.SingleOrDefault(d => d.Contract.Identity == id)
        ?? throw new InvalidDataException($"本机未提供设备接口 {id.Id} v{id.Version}。");

    internal static DeviceDriver Driver(DeviceDomain domain, string language, string? source = null,
        string? id = null, string version = "1.0.0")
    {
        var name = Template(domain);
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

    public void CheckBindings(IReadOnlyList<DeviceRole> roles, IReadOnlySet<string> active)
    {
        // Independent source checks may have several unrelated rails. Only an active external
        // meter couples the roles into a single circuit, which must then have an unambiguous route.
        if (!roles.Any(r => active.Contains(r.Id) && StandardDomains.ReadsCircuit(r.Driver.Interface))) return;
        bool Present(TestContractId id)
        {
            var controls = roles.Where(r => r.Driver.Interface == id).ToArray();
            if (controls.Length > 1) throw new InvalidDataException("模拟电路只支持一台同类激励、负载或开关。");
            if (controls.Length == 1 && !active.Contains(controls[0].Id))
                throw new InvalidDataException($"模拟电路已绑定 {controls[0].Id}，请添加有效操作或移除该角色。");
            return controls.Length == 1;
        }
        bool voltage = Present(VoltageSource.Contract.Identity);
        bool load = Present(ElectronicLoad.Contract.Identity);
        if (Present(CurrentSource.Contract.Identity) && (voltage || load))
            throw new InvalidDataException("模拟电流源使用固定 10 Ω 电阻，不能同时接电压源或电子负载。");
        Present(Relay.Contract.Identity);
        Present(SwitchMatrix.Contract.Identity);
    }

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
    private readonly Dictionary<string, SimulatedSource> _scpi = [];
    private readonly Dictionary<string, BoundDevice[]> _stations;
    public TestExtensionId Identity => new("ate.simulation", 1);
    public ITestEngineExtension[] Providers => [this];

    private readonly DriverMonitor? _monitor;
    internal bool AnyEnabled => _scpi.Values.Any(s => s.Enabled);

    internal SimulationBatch(IReadOnlyList<BoundDevice> devices, DriverMonitor? monitor = null)
    {
        _monitor = monitor;
        _unique = devices.DistinctBy(d => d.Id).ToArray();
        _stations = devices.GroupBy(d => d.Station).ToDictionary(g => g.Key, g => g.ToArray());
    }

    public void Select(BoundDevice device)
    {
        if (!StandardDomains.ReadsCircuit(device.Driver.Interface)) return;
        // The engine holds all station devices for this run. A shared meter can only change
        // circuits after the preceding station has finished, including registered shutdown.
        var roles = _stations[device.Station];
        SimulatedSource? Find(TestContractId id) => roles.SingleOrDefault(d => d.Driver.Interface == id) is { } binding
            ? _scpi[binding.Id] : null;
        var source = Find(VoltageSource.Contract.Identity);
        var load = Find(ElectronicLoad.Contract.Identity);
        var currentSource = Find(CurrentSource.Contract.Identity);
        var relay = Find(Relay.Contract.Identity);
        var matrix = Find(SwitchMatrix.Contract.Identity);
        double supply = source?.Output ?? 4.99;
        double current = supply > 0 ? load?.Output ?? (source == null ? 0.5 : 0) : 0;
        double voltage = Math.Max(0, supply - .03 * current);
        if (currentSource != null) (voltage, current) = (10 * currentSource.Output, currentSource.Output);
        // Only input 1 to column 1 is wired to the DUT. All other routes terminate on unused contacts.
        if (relay is { Enabled:false } || matrix != null && matrix.Address != 101) (voltage, current) = (0, 0);
        _scpi[device.Id].Circuit = () => (voltage, current);
    }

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
            var domain = DeviceHost.Current.Describe(driver.Interface);
            Task<ITestDeviceSession> Script(TestServicePlan services, Func<ITestServiceResolver, IScriptDevicePolicy> create)
            {
                var plugins = BuiltInDriver.Create(SimulationRuntime.Template(domain), driver.Source, contract,
                    domain.Service!, driver.Id, driver.Version);
                var grant = new ScriptServiceGrant(plugins, driver.Id, services, create);
                if (batch._monitor is { } monitor)
                    grant = grant with { Debug = monitor.Debug, Diagnostic = monitor.Diagnose };
                var extension = new ScriptDeviceExtension(plugins, driver.Id, driver.Interface, grant);
                return extension.CreateProvider(contract).OpenAsync(definition, token);
            }
            if (domain == SimulationRuntime.Temperature)
            {
                string id = "probe-" + Guid.NewGuid().ToString("N");
                var profile = TemperatureProbe.Profile(id, 235, link.Fault == "crc", link.Fault == "short",
                    link.TimeoutMs, link.Baud, batch._monitor);
                return Script(BuiltInDriver.Bind(profile, domain.Service!),
                    r => new TemperatureProbe.Policy(r.Get<IByteExchangeService>("transport"), id));
            }
            if (FrameDomains.All.Contains(domain))
            {
                var fixture = new FrameSimulator(domain, link, batch._monitor);
                batch._instruments.Add(fixture);
                return Script(BuiltInDriver.Bind(fixture.Profile, domain.Service!),
                    r => new FramePolicy(r.Get<IByteExchangeService>("transport"), domain, fixture.Id));
            }
            bool load = domain == SimulationRuntime.Load;
            var model = domain.TemplateName != null ? "SIM-" + domain.TemplateName.ToUpperInvariant() :
                domain == SimulationRuntime.Source ? "SIM-DC" : load ? "SIM-LOAD" : "SIM-DMM";
            var instrument = new SimulatedSource(link.Transport == "tcp", link.TimeoutMs, link.Baud, link.Terminator, model:model)
                { Fault = Enum.Parse<SourceFault>(link.Fault, ignoreCase: true), Monitor = batch._monitor };
            batch._instruments.Add(instrument);
            batch._scpi.Add(device.Id, instrument);
            var plan = BuiltInDriver.Bind(instrument.Profile, ScpiSource.Requirement);
            if (domain.TemplateName != null)
                return Script(plan, r => new InstrumentPolicy(r, domain, model, instrument.Id));
            if (domain != SimulationRuntime.Source)
                return Script(plan, r => new ScpiPeripheral(r, instrument.Id, load, _ => { }));
            ScpiSource Create(ITestServiceResolver services) => new(services, instrument.Id, _ => { }, synchronizeWrites:true);
            if (driver.Language == "C#") return new ManagedScpiSource(plan, Create).OpenAsync(definition, token);
            return Script(plan, Create);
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
