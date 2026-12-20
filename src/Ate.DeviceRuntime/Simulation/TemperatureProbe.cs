using System.Text.Json;
using Ate.Scripts;
using SimpleSharp.Communication.Simulation;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Communication;

namespace Ate.Simulation;

/// <summary>Read-only simulation of a UART temperature register with a Modbus RTU frame.</summary>
internal sealed class TemperatureProbe : ITestEngineExtension
{
    private static readonly TestParameter Value = new("temperature", TestValueKind.Number, Unit: "degC");
    internal static readonly TestDeviceInterface Contract = new(new("simulation.thermometer", 1),
        [new("readTemperature", [], [Value])]);
    internal static readonly TestServiceRequirement Requirement = new("transport", CommunicationServices.Bytes);
    private static readonly byte[] Request = Convert.FromHexString("010300000001840A");
    public TestExtensionId Identity => new("thermal", 1);
    public void Register(TestExtensionBuilder builder)
    {
        builder.RegisterDeviceInterface(Contract);
        builder.RegisterStep(new("thermal.read", 1, [], [Value], () => new Read())
        {
            RequiredDeviceInterfaces = new Dictionary<string, TestContractId> { ["probe"] = Contract.Identity }
        });
    }

    private sealed class Read : ITestStep
    {
        public async Task<TestStepOutput> ExecuteAsync(TestStepContext context, CancellationToken token) =>
            new(await context.DeviceAsync("probe", "readTemperature", cancellationToken: token));
    }

    internal sealed class Policy(IByteExchangeService wire, string id) : IScriptDevicePolicy
    {
        public IReadOnlyDictionary<string, string[]> Methods { get; } = new Dictionary<string, string[]> { ["transport"] = ["exchange"] };
        public Task<TestDeviceIdentity> IdentifyAsync(CancellationToken token) =>
            Task.FromResult(new TestDeviceIdentity(id, "SIM-RTU", new HashSet<string> { "readTemperature" }, true));
        public Task<bool> VerifySafeStateAsync(CancellationToken token) => Task.FromResult(true); // Passive virtual sensor.
        private Guid _observed;
        private double _expected;
        public void VerifyResult(TestDeviceOperation operation, IReadOnlyDictionary<string, TestValue> result)
        {
            if (operation.Id != _observed || result["temperature"].Number != _expected)
                throw new InvalidDataException("温度与原始帧不匹配。");
        }
        public async Task<JsonElement> InvokeAsync(TestDeviceOperation operation, int sequence, string alias, string method,
            JsonElement arguments, CancellationToken token)
        {
            if (alias != "transport" || method != "exchange" || sequence != 1 || arguments.GetArrayLength() != 2 ||
                arguments[1].GetInt32() != 7 || arguments[0].GetArrayLength() != Request.Length ||
                !arguments[0].EnumerateArray().Select(x => x.GetByte()).SequenceEqual(Request))
                throw new InvalidDataException("Only one read of the temperature register is permitted.");
            operation.CheckDispatch();
            var response = await wire.ExchangeAsync(Request, 7, token);
            if (response[0] != 1 || response[1] != 3 || response[2] != 2 || Crc(response) != 0)
                throw new InvalidDataException("温度帧地址、长度或校验码无效。");
            _observed = operation.Id;
            _expected = System.Buffers.Binary.BinaryPrimitives.ReadInt16BigEndian(response.AsSpan(3)) / 10d;
            return JsonSerializer.SerializeToElement(response.Select(value => (int)value));
        }

        public Task<IReadOnlyDictionary<string, TestValue>> CleanupAsync(TestDeviceOperation context, string operation,
            IReadOnlyDictionary<string, TestValue> inputs, CancellationToken token) => throw new InvalidOperationException();
    }

    internal static ushort Crc(ReadOnlySpan<byte> bytes)
    {
        ushort crc = 0xffff;
        foreach (byte value in bytes)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++) crc = (ushort)((crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xa001));
        }
        return crc;
    }

    internal static CommunicationServiceProfile Profile(string id, short raw, bool corrupt, bool truncate,
        int timeoutMs = 400, int baud = 115200, DriverMonitor? monitor = null)
    {
        Task<byte[]> Respond(byte[] bytes, CancellationToken cancellation)
        {
            if (!bytes.SequenceEqual(Request)) throw new IOException("Unexpected wire request.");
            byte[] frame = [1, 3, 2, (byte)(raw >> 8), (byte)raw, 0, 0];
            ushort crc = Crc(frame.AsSpan(0, 5));
            frame[5] = (byte)crc;
            frame[6] = (byte)(crc >> 8);
            if (corrupt) frame[4] ^= 1;
            return Task.FromResult(truncate ? frame[..4] : frame);
        }
        var protocol = new ByteSimulator(SimulatedRequests.EachWrite(), async (bytes, token) =>
            new(await (monitor == null ? Respond(bytes, token) : monitor.Exchange(bytes, () => Respond(bytes, token)))));
        return CommunicationServiceProfile.VirtualUart("probe", id, () => protocol.CreateStream(), false, timeoutMs, baudRate:baud);
    }

    internal static async Task<(TestRunResult Result, bool Quarantined)> MeasureAsync(string root, short raw,
        bool corrupt = false, bool truncate = false, string? source = null, CancellationToken token = default)
    {
        string id = "probe-" + Guid.NewGuid().ToString("N");
        var profile = Profile(id, raw, corrupt, truncate);
        var plugins = BuiltInDriver.Create("temperature", source ?? BuiltInDriver.Read("temperature"), Contract, Requirement);
        var driver = new ScriptDeviceExtension(plugins, "sim-temperature", Contract.Identity,
            new(plugins, "sim-temperature", BuiltInDriver.Bind(profile, Requirement), r => new Policy(r.Get<IByteExchangeService>("transport"), id)));
        var registry = TestRegistry.Create(new TemperatureProbe(), driver);
        await using var data = new TestDataStore(root);
        await using var host = new TestEngineHost(registry, data);
        host.Devices.Add(new(id, driver.ProviderId, 1, new Dictionary<string, TestValue>()));
        await host.Devices.ConnectAsync(id, token);
        host.ConfigureStation(new("A", [new("probe", id)]));
        var plan = registry.Compile(new TestPlanDefinition { Id = "temperature", Main = new() { Id = "sample", TypeId = "thermal.read" } });
        var run = host.Submit("A", "temperature", plan);
        using var registration = token.Register(run.Cancel);
        return (await run.Completion, host.Resources.Snapshot().Any(r => r.Quarantined));
    }
}
