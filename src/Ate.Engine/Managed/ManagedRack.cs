using SimpleSharp.TestEngine;

namespace Ate.Scripts;

// One simulated circuit per station. The host acquires all three devices before
// the first stimulus. Its evidence records each operation and each independent readback.
internal sealed class ManagedRack(string station, LabPlan lab)
{
    private static readonly Dictionary<string, string[]> Operations = new(StringComparer.Ordinal)
    {
        ["supply"] = ["setVoltage", "disableOutput", "readOutput"],
        ["load"] = ["setCurrent", "disableInput", "readInput"],
        ["meter"] = ["measureVoltage", "measureCurrent"]
    };

    internal static readonly IReadOnlyDictionary<string, string> Required =
        Operations.ToDictionary(p => p.Key, p => p.Value[0], StringComparer.Ordinal);

    private bool _supply, _load;
    private double _volts, _amps;

    internal static async Task ConnectAsync(TestEngineHost host, string station, LabPlan lab, CancellationToken token)
    {
        var rack = new ManagedRack(station, lab);
        var roles = new List<TestDeviceRole>();
        foreach (var route in lab.Routes)
        {
            string id = $"virtual-{station}-{route.Driver}";
            string identity = $"SIMULATED:cs-{station}-{route.Driver}";
            host.Devices.RegisterProvider(id, 1, () => new Provider(rack, route, identity));
            host.Devices.Add(new(id, id, 1, new Dictionary<string, TestValue>(), identity));
            roles.Add(new(route.Driver, id));
            await host.Devices.ConnectAsync(id, token);
        }
        host.ConfigureStation(new(station, roles));
    }

    private sealed class Provider(ManagedRack rack, Route route, string identity) : ITestDeviceProvider
    {
        public Task<ITestDeviceSession> OpenAsync(TestDeviceDefinition definition, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult<ITestDeviceSession>(new Session(rack, route, identity));
        }
    }

    private sealed class Session(ManagedRack rack, Route route, string identity) : ITestDeviceSession
    {
        public TestDeviceIdentity Identity { get; } = new(identity, $"C# DC/1 · {route.Role}",
            Operations[route.Driver].ToHashSet(StringComparer.Ordinal), Simulation: true);

        public Task<bool> VerifySafeStateAsync(CancellationToken token) => Task.FromResult(route.Driver switch
        {
            "supply" => !rack._supply, "load" => !rack._load, _ => true
        });
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public Task<IReadOnlyDictionary<string, TestValue>> ExecuteAsync(string operation,
            IReadOnlyDictionary<string, TestValue> inputs, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!Identity.Capabilities.Contains(operation) || inputs["role"].Text != route.Role)
                throw new InvalidDataException("不支持此仿真操作。");
            double raw = rack.Exchange(operation, inputs["argument"].Number);
            return Task.FromResult<IReadOnlyDictionary<string, TestValue>>(new Dictionary<string, TestValue>
                { ["raw"] = TestValue.Numeric(raw) });
        }
    }

    private double Exchange(string operation, double argument)
    {
        switch (operation)
        {
            case "setVoltage": _supply = true; _volts = argument; break;
            case "setCurrent": _load = true; _amps = argument; break;
            case "measureVoltage":
                return _supply ? _volts - .01 - lab.Resistance * _amps - (station == lab.FaultStation ? .25 : 0) : 0;
            case "measureCurrent": return _load ? _amps : 0;
            case "disableInput": _load = false; _amps = 0; break;
            case "disableOutput": _supply = false; _volts = 0; break;
            case "readInput": return _load ? 1 : 0;
            case "readOutput": return _supply ? 1 : 0;
            default: throw new InvalidDataException("未授权的仿真设备命令。");
        }
        return 0;
    }
}
