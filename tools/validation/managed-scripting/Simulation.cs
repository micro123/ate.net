using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Ate.Power;
using SimpleSharp.TestEngine;

// Only the simulated meter is replaceable. The host owns the circuit and cleanup.
internal sealed class Simulation(Child meter) : ITestEngineExtension, ITestDeviceProvider
{
    internal static readonly Dictionary<string, TestDeviceInterface> Contracts = new()
    {
        ["supply"] = VoltageSource.Contract, ["load"] = ElectronicLoad.Contract, ["meter"] = DcMultimeter.Contract
    };
    private double _voltage, _current;
    private bool _enabled, _loaded;
    internal bool Off => !_enabled && !_loaded;
    public TestExtensionId Identity { get; } = new("example.devices", 1);
    public void Register(TestExtensionBuilder builder)
    {
        foreach (var (role, contract) in Contracts)
            builder.ImplementDeviceInterface(role, 1, contract.Identity, contract.Methods.Select(m => m.Name).ToArray(), _ => this);
    }

    public Task<ITestDeviceSession> OpenAsync(TestDeviceDefinition def, CancellationToken token) =>
        Task.FromResult<ITestDeviceSession>(new Session(this, def.Id));

    private sealed class Session(Simulation sim, string role) : ITestDeviceSession
    {
        public TestDeviceIdentity Identity { get; } = new("demo-" + role, "DC5",
            Contracts[role].Methods.Select(m => m.Name).ToHashSet(), Simulation: true);
        public Task<bool> VerifySafeStateAsync(CancellationToken token) => Task.FromResult(
            role switch { "supply" => !sim._enabled, "load" => !sim._loaded, _ => true });
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public Task<IReadOnlyDictionary<string, TestValue>> ExecuteAsync(string method,
            IReadOnlyDictionary<string, TestValue> input, CancellationToken token) =>
            sim.Invoke(role, method, input, token);
    }

    private async Task<IReadOnlyDictionary<string, TestValue>> Invoke(string role, string method,
        IReadOnlyDictionary<string, TestValue> input, CancellationToken token)
    {
        var result = new Dictionary<string, TestValue>();
        double current = _loaded ? _current : 0;
        double voltage = _enabled ? _voltage - 0.01 - 0.03 * current : 0;
        switch (role, method)
        {
            case ("supply", VoltageSource.SetVoltage):
                _voltage = Range(input["voltage"].Number, 30);
                break;
            case ("supply", VoltageSource.EnableOutput): _enabled = true; break;
            case ("supply", VoltageSource.DisableOutput): _enabled = false; break;
            case ("supply", VoltageSource.Readback):
                result["reading"] = TestValue.Record(new Dictionary<string, TestValue>
                {
                    ["voltage"] = TestValue.Numeric(voltage, "V"), ["enabled"] = TestValue.Bool(_enabled)
                });
                break;
            case ("load", ElectronicLoad.Set): _current = Range(input["current"].Number, 5); break;
            case ("load", ElectronicLoad.Enable): _loaded = true; break;
            case ("load", ElectronicLoad.Disable): _loaded = false; break;
            case ("load", ElectronicLoad.Read):
                result["enabled"] = TestValue.Bool(_loaded);
                result["current"] = TestValue.Numeric(current, "A");
                break;
            case ("meter", DcMultimeter.Voltage):
            case ("meter", DcMultimeter.Current):
                var volts = method == DcMultimeter.Voltage;
                var expected = volts ? voltage : current;
                await meter.Send(new(method), token);
                if (await meter.Receive(token) != new Frame("query", Query: volts ? "MEAS:VOLT?" : "MEAS:CURR?"))
                    throw new InvalidDataException("Unexpected meter query.");
                await meter.Send(new("number", expected), token);
                if ((await meter.Receive(token)).Number("reading") != expected)
                    throw new InvalidDataException("Driver result differs from the simulated response.");
                result[volts ? "voltage" : "current"] = TestValue.Numeric(expected, volts ? "V" : "A");
                break;
            default: throw new InvalidDataException("Unexpected device call.");
        }
        return result;
    }

    private static double Range(double n, double max) =>
        double.IsFinite(n) && n >= 0 && n <= max ? n : throw new InvalidDataException("Setpoint outside the simulator range.");
}
