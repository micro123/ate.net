using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.ScpiSimulation;

namespace Ate;

public enum LoadFault { None, Open, HalfResistance }

// An isolated, stateless AC load per station. The stimulus is the captured RMS, not a second acquisition.
internal sealed class SimulatedLoad(LoadFault fault) : ITestDeviceProvider
{
    private const string Provider = "ate.sim-load";

    public static async Task ConnectAsync(ScpiSimulationWorkspace workspace, Release release,
        CancellationToken token = default, LoadFault fault = LoadFault.None, string? debugStation = null, string? debugMeter = null)
    {
        var host = workspace.Host;
        if (release.Program.UsesLoad)
            host.Devices.RegisterProvider(Provider, 1, () => new SimulatedLoad(fault));
        foreach (var station in workspace.Configuration.Stations)
        {
            var roles = station.Roles.ToList();
            if (station.Id == debugStation)
            {
                roles.RemoveAll(role => role.Role == "meter");
                roles.Add(new("meter", debugMeter ?? throw new ArgumentNullException(nameof(debugMeter))));
            }
            if (release.Program.UsesLoad)
            {
                string id = "load-" + station.Id;
                host.Devices.Add(new(id, Provider, 1, new Dictionary<string, TestValue>(), "SIMULATED:" + id));
                roles.Add(new("load", id));
                await host.Devices.ConnectAsync(id, token);
            }
            if (release.Program.UsesLoad || station.Id == debugStation)
                host.ConfigureStation(station with { Roles = roles });
        }
        await workspace.ConnectAsync(token);
    }

    public Task<ITestDeviceSession> OpenAsync(TestDeviceDefinition definition, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (definition.Id is not ("load-A" or "load-B" or "load-C" or "load-D"))
            throw new InvalidDataException("无效模拟负载。");
        return Task.FromResult<ITestDeviceSession>(new Session(definition.Id, definition.Id == "load-C" ? fault : LoadFault.None));
    }

    private sealed class Session(string id, LoadFault mode) : ITestDeviceSession
    {
        public TestDeviceIdentity Identity { get; } = new("SIMULATED:" + id, "AC resistive load v1",
            new HashSet<string> { "sample" }, Simulation: true);
        public Task<bool> VerifySafeStateAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<IReadOnlyDictionary<string, TestValue>> ExecuteAsync(string operation,
            IReadOnlyDictionary<string, TestValue> inputs, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (operation != "sample" || inputs.GetValueOrDefault("rms") is not { Kind: TestValueKind.Number, Unit: "V", Number: >= 0 } v ||
                inputs.GetValueOrDefault("resistance") is not { Kind: TestValueKind.Number, Unit: "Ohm", Number: >= 1 and <= 10000 } r)
                throw new TestStepException("LoadInput", "模拟负载输入无效。");
            double current = mode switch
            {
                LoadFault.Open => 0,
                LoadFault.HalfResistance => v.Number * 2000 / r.Number,
                LoadFault.None => v.Number * 1000 / r.Number,
                _ => throw new TestStepException("LoadMode", "未知负载模式。")
            };
            return Task.FromResult<IReadOnlyDictionary<string, TestValue>>(new Dictionary<string, TestValue>
            {
                ["current"] = TestValue.Numeric(current, "mA"),
                ["power"] = TestValue.Numeric(v.Number * current, "mW"),
                ["mode"] = TestValue.String(mode.ToString())
            });
        }
    }

    public static TestStepRegistration Registration() => new("ate.load", 1,
        [new("rms", TestValueKind.Number, Unit: "V", Minimum: 0), new("resistance", TestValueKind.Number, Unit: "Ohm", Minimum: 1, Maximum: 10000)],
        [new("current", TestValueKind.Number, Unit: "mA"), new("power", TestValueKind.Number, Unit: "mW"), new("mode", TestValueKind.Text)],
        () => new Sample(), RequiredDeviceCapabilities: new Dictionary<string, string> { ["load"] = "sample" });

    private sealed class Sample : ITestStep
    {
        public async Task<TestStepOutput> ExecuteAsync(TestStepContext context, CancellationToken cancellationToken) =>
            new(await context.DeviceAsync("load", "sample", context.Inputs, cancellationToken));
    }
}
