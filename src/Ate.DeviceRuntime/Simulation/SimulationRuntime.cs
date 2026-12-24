using Ate.Devices;
using Ate.DeviceSdk;
using Ate.Extensions;
using Ate.Instruments;
using Ate.Power;
using Ate.Scripts;
using Ate.Visual;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Communication;
using static Ate.Simulation.SimulatorLeases;

namespace Ate.Simulation;

/// <summary>The only composition root for simulated device projects, shared by Studio and Runner.</summary>
internal sealed partial class SimulationRuntime(DeviceAudience audience) : IDeviceRuntime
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
        }) { DrivesOutputCircuit=true, ApproveLeases = Simulator(new(DeviceLeaseScope.Item, [])
            { Output=new(VoltageSource.EnableOutput,VoltageSource.DisableOutput,VoltageSource.Readback,VoltageSource.SetVoltage) }) };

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
        }) { DrivesOutputCircuit=true, ApproveLeases = Simulator(new(DeviceLeaseScope.Item, [])
            { Output=new(ElectronicLoad.Enable,ElectronicLoad.Disable,ElectronicLoad.Read,ElectronicLoad.Set) }) };
    internal static readonly DeviceDomain Meter = new("直流万用表", new DcMultimeter(), DcMultimeter.Contract,
        ScpiSource.Requirement, ["JavaScript"], ["tcp", "uart"], ["none", "identity", "late", "disconnect", "malformed"],
        [new("测量输出电压", DcMultimeter.Contract.Methods[0], "voltage"),
            new("测量输出电流", DcMultimeter.Contract.Methods[1], "current")])
    { ReadsOutputCircuit=true, ApproveLeases = Simulator(new(DeviceLeaseScope.Operation | DeviceLeaseScope.Item,
        [DcMultimeter.Voltage, DcMultimeter.Current], IndependentChannels: 2)) };
    internal static readonly DeviceDomain Temperature = new("温度采集", new TemperatureProbe(), TemperatureProbe.Contract,
        TemperatureProbe.Requirement, ["JavaScript"], ["uart"], ["none", "crc", "short"],
        [new("读取温度", TemperatureProbe.Contract.Methods[0], "temperature")])
    { ApproveLeases = Simulator(new(DeviceLeaseScope.Operation | DeviceLeaseScope.Item, ["readTemperature"])) };

    internal static readonly DeviceDomain[] Domains = [Source, Load, Meter, Temperature, ..StandardDomains.All, ..FrameDomains.All,
        SignalDomains.Generator, SignalDomains.Recorder];
    internal static readonly DeviceDomain[] ScriptDomains = [..Domains.Where(d => d.Languages.Contains("JavaScript"))];

    internal static string Template(DeviceDomain domain) => domain == Source ? "source" : domain == Load ? "load" :
        domain == Meter ? "meter" : domain == Temperature ? "temperature" :
        domain.TemplateName ?? throw new InvalidDataException("未知驱动模板。");

    public DeviceDomain Describe(TestContractId id, string? definition = null)
    {
        if (definition == null) return Domains.SingleOrDefault(d => d.Contract.Identity == id)
            ?? throw new InvalidDataException($"本机未提供设备接口 {id.Id} v{id.Version}。");
        var spec = LineDefinition.Parse(definition);
        if (spec.Identity != id || Domains.Any(d => d.Contract.Identity == id))
            throw new InvalidDataException("自定义设备类型与接口声明不符或占用内置标识。");
        return spec.Domain;
    }

    internal static string SourceFor(DeviceDomain domain) => domain.Definition is { } text
        ? LineDefinition.Parse(text).Generate() : BuiltInDriver.Read(Template(domain)).ReplaceLineEndings("\n");

    internal static DeviceDriver Driver(DeviceDomain domain, string language, string? source = null,
        string? id = null, string version = "1.0.0")
    {
        var name = Template(domain);
        var template = language == "C#" ? "" : SourceFor(domain);
        var code = language == "C#" ? "" : source?.ReplaceLineEndings("\n") ?? template;
        id ??= (language == "C#" ? "managed-" : code == template ? "sim-" : "custom-") + name;
        return new DeviceDriver(id, version, language, domain.Extension.Identity, domain.Contract.Identity,
            domain.Service, code, "") { Definition = domain.Definition }.Seal();
    }

    public void Authorize(IReadOnlyList<DeviceDriver> drivers, bool segmented = false)
    {
        var catalog = DeviceExtensionStore.Local.Read();
        foreach (var driver in drivers) catalog.Authorize(driver, audience, segmented);
    }

    public IDeviceBatch Prepare(IReadOnlyList<BoundDevice> devices, EnvironmentSession? environment = null) =>
        new SimulationBatch(devices,environment:environment);

    public void CheckBindings(IReadOnlyList<DeviceRole> roles, IReadOnlySet<string> active, CompositeSetup? composition = null)
    {
        // Independent source checks may have several unrelated rails. Only an active external
        // meter couples the roles into a single circuit, which must then have an unambiguous route.
        if (!roles.Any(r => active.Contains(r.Id) && composition?.Find(r.Id) == null && StandardDomains.ReadsCircuit(r.Driver.Interface))) return;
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
        var generators = roles.Where(r => SimulationBatch.IsSine(r.Driver)).ToArray();
        if (generators.Length != 0 && (generators.Length != 1 || !active.Contains(generators[0].Id) ||
            voltage || load || Present(CurrentSource.Contract.Identity) || Present(Relay.Contract.Identity) ||
            Present(SwitchMatrix.Contract.Identity) || roles.Any(r => active.Contains(r.Id) &&
                StandardDomains.ReadsCircuit(r.Driver.Interface) && r.Driver.Interface != StandardDomains.Scope.Contract.Identity)))
            throw new InvalidDataException("信号源仿真需要一个启用的激励源和示波器，不支持混接其他测量电路。");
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
internal sealed partial class SimulationBatch : IDeviceBatch, ITestEngineExtension
{
    private readonly BoundDevice[] _unique;
    private readonly List<IAsyncDisposable> _instruments = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SimulatedSource> _scpi = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, LineSimulator> _lines = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, LinePolicy> _policies = new();
    private readonly Dictionary<string, BoundDevice[]> _stations;
    public TestExtensionId Identity => new("ate.simulation", 1);
    public ITestEngineExtension[] Providers => [this];

    private readonly DriverMonitor? _monitor;
    internal bool AnyEnabled => _scpi.Values.Any(s => s.Enabled) || _lines.Values.Any(s => s.Enabled);
    internal static bool IsSine(DeviceDriver driver) =>
        driver.Definition is { } text && LineDefinition.Parse(text).Sine != null;

    internal SimulationBatch(IReadOnlyList<BoundDevice> devices, DriverMonitor? monitor = null, EnvironmentSession? environment = null)
    {
        _environment=environment;
        _monitor = monitor;
        _unique = devices.DistinctBy(d => d.Id).ToArray();
        _stations = devices.GroupBy(d => d.Station).ToDictionary(g => g.Key, g => g.ToArray());
    }

    public DeviceExcitation? Excitation(BoundDevice device)
    {
        if (_lines.TryGetValue(device.Id, out var line) && line.Definition.Waveform != null)
            return line.Signal(device.Role);
        return _scpi.TryGetValue(device.Id, out var instrument) ? instrument.Excitation : null;
    }

    public void Select(BoundDevice device)
    {
        if (_lines.TryGetValue(device.Id, out var line)) line.Select(device.Station);
        if (device.Composite != null || !StandardDomains.ReadsCircuit(device.Driver.Interface)) return;
        // The engine serializes meter calls. Segmented simulation additionally owns the
        // environment route from before circuit selection through the completed reading.
        var roles = _stations[device.Station];
        var generator = roles.SingleOrDefault(d => IsSine(d.Driver));
        if (generator != null)
        {
            var signal = _lines[generator.Id];
            signal.Select(device.Station);
            _scpi[device.Id].Excitation = signal.Signal(generator.Role);
            _scpi[device.Id].Circuit = () => (0, 0);
            return;
        }
        _scpi[device.Id].Excitation = null;
        SimulatedSource? Find(TestContractId id) => roles.SingleOrDefault(d => d.Driver.Interface == id) is { } binding
            ? _scpi[binding.Id] : null;
        double? Output(TestContractId id) => roles.SingleOrDefault(d => d.Driver.Interface == id) is { } binding
            ? binding.Composite is { } entry ? _scpi[binding.Id].Composite!.Output(entry.Binding.Port,entry.Function) :
                _scpi[binding.Id].Output : null;
        var source = Output(VoltageSource.Contract.Identity);
        var load = Output(ElectronicLoad.Contract.Identity);
        var currentSource = Find(CurrentSource.Contract.Identity);
        var relay = Find(Relay.Contract.Identity);
        var matrix = Find(SwitchMatrix.Contract.Identity);
        double supply = source ?? 4.99;
        double current = supply > 0 ? load ?? (source == null ? 0.5 : 0) : 0;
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
            var domain = device.Driver.Domain;
            var api = device.Composite?.Device.Contract ?? domain.Contract;
            builder.ImplementDeviceInterface(device.Id, 1, api.Identity,
                api.Methods.Select(m => m.Name), contract => new Provider(this, device, contract));
        }
    }

    public async Task ConnectAsync(TestEngineHost host, CancellationToken token, IReadOnlySet<string>? stations = null)
    {
        var selected = stations?.SelectMany(s=>_stations.GetValueOrDefault(s)??[]).Select(d=>d.Id).ToHashSet();
        foreach (var device in _unique)
        {
            if (selected!=null && !selected.Contains(device.Id)) continue;
            token.ThrowIfCancellationRequested();
            host.Devices.Add(new(device.Id, device.Id, 1, new Dictionary<string, TestValue>()));
            await host.Devices.ConnectAsync(device.Id, token).ConfigureAwait(false);
        }
    }

    private sealed class Provider(SimulationBatch batch, BoundDevice device, TestDeviceInterface contract) : ITestDeviceProvider
    {
        public Task<ITestDeviceSession> OpenAsync(TestDeviceDefinition definition, CancellationToken token) =>
            batch._environment==null ? OpenPhysical(definition,token) :
                batch.BorrowAsync(device,()=>OpenPhysical(definition,token),token);

        private Task<ITestDeviceSession> OpenPhysical(TestDeviceDefinition definition, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var link = device.Link;
            var driver = device.Driver;
            if (definition.Id != device.Id || definition.Configuration.Count != 0 ||
                (device.Composite?.Device.Contract.Identity ?? driver.Interface) != contract.Identity)
                throw new InvalidDataException("设备身份或配置与冻结的工位不一致。");
            if (batch.OpenLocal != null) return batch.OpenLocal(device,batch._buffers,token);
            if (driver.Domain == SignalDomains.Generator || driver.Domain == SignalDomains.Recorder)
                return Task.FromResult<ITestDeviceSession>(new SignalSession(batch,device));
            if (device.Composite is { } endpoint) return batch.OpenComposite(device, endpoint.Device, contract, definition, token);
            var domain = driver.Domain;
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
            if (driver.Definition is { } text)
            {
                var simulator = new LineSimulator(LineDefinition.Parse(text), link, batch._monitor, device.Waveforms);
                batch._lines[device.Id]=simulator;
                return Script(BuiltInDriver.Bind(simulator.Profile, domain.Service!),
                    r => batch._policies[device.Id] = new LinePolicy(r.Get<IByteExchangeService>("transport"), simulator));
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
            batch._scpi[device.Id]=instrument;
            var plan = BuiltInDriver.Bind(instrument.Profile, ScpiSource.Requirement);
            if (domain.TemplateName != null)
                return Script(plan, r => { Track(r); return new InstrumentPolicy(r, domain, model, instrument.Id); });
            void Track(ITestServiceResolver services) => batch._buses[device.Id] = services.Get<IScpiService>("scpi");
            if (domain != SimulationRuntime.Source)
                return Script(plan, r => { Track(r); return new ScpiPeripheral(r, instrument.Id, load, _ => { }); });
            ScpiSource Create(ITestServiceResolver services)
            {
                Track(services);
                return new(services, instrument.Id, _ => { }, synchronizeWrites:true);
            }
            if (driver.Language == "C#") return new ManagedScpiSource(plan, Create).OpenAsync(definition, token);
            return Script(plan, Create);
        }
    }

    public async ValueTask DisposeAsync()
    {
        List<Exception> failures = [];
        await CloseSessionsAsync(failures).ConfigureAwait(false);
        for (int i = _instruments.Count - 1; i >= 0; i--)
        {
            try { await _instruments[i].DisposeAsync().ConfigureAwait(false); }
            catch (Exception error) { failures.Add(error); }
        }
        _instruments.Clear();
        if (failures.Count != 0) throw new AggregateException(failures);
    }
}
