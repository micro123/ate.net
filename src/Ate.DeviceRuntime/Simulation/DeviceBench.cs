using Ate.Power;
using Ate.Scripts;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Communication;
using System.Collections.Concurrent;
using System.Text.Json;

namespace Ate.Simulation;

internal static class BuiltInDriver
{
    internal static string Read(string name)
    {
        using var stream = typeof(BuiltInDriver).Assembly.GetManifestResourceStream("Ate.Drivers." + name + ".js")
            ?? throw new InvalidDataException("缺少内置驱动。");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal static PluginLock Create(string name, string source, TestDeviceInterface contract, TestServiceRequirement service,
        string? id = null, string version = "1.0.0")
    {
        var declaration = JsonSerializer.Serialize(new { Interface = contract.Identity.Id, contract.Identity.Version,
            Methods = contract.Methods.Select(m => m.Name), Requires = new[] { service } });
        var package = PluginPackage.Seal(new(id ?? "sim-" + name, version, name + ".js", "driver", "",
            new([new(name + ".js", source), new("device-interface.json", declaration)])));
        return new([new(package, "driver")]);
    }

    internal static TestServicePlan Bind(CommunicationServiceProfile profile, TestServiceRequirement service) =>
        TestRegistry.Create(new CommunicationServices(profile)).CompileServices([service],
            new Dictionary<string, string> { [service.Alias] = "connection" }, [new("connection", profile.Provider)]);
}

internal sealed class DeviceBench : IAsyncDisposable
{
    internal TestEngineHost Host { get; }
    internal TestRegistry Registry { get; }
    internal TestDataStore Data { get; }
    internal SimulatedSource Instrument { get; }
    internal readonly ConcurrentQueue<CommunicationTrace> Trace = new();

    internal DeviceBench(string root, bool script, bool tcp, int timeoutMs = 2000, int baud = 115200,
        string terminator = "lf", int port = 0, string? source = null, string id = "supply")
    {
        Instrument = new(tcp, timeoutMs, baud, terminator, port);
        try
        {
            var plan = BuiltInDriver.Bind(Instrument.Profile, ScpiSource.Requirement);
            ScpiSource Create(ITestServiceResolver services) => new(services, Instrument.Id, Trace.Enqueue);
            ITestEngineExtension driver;
            if (script)
            {
                var plugins = BuiltInDriver.Create("source", source ?? BuiltInDriver.Read("source"), VoltageSource.Contract, ScpiSource.Requirement);
                driver = new ScriptDeviceExtension(plugins, "sim-source", VoltageSource.Contract.Identity,
                    new(plugins, "sim-source", plan, Create));
            }
            else driver = new ManagedScpiSource(plan, Create);
            Registry = TestRegistry.Create(new PowerExtension(), driver);
            Data = new TestDataStore(root);
            Host = new(Registry, Data);
            Host.Devices.Add(new(id, driver.Identity.Id, 1, new Dictionary<string, TestValue>(), "sim-dc:" + Instrument.Id));
            DeviceId = id;
        }
        catch
        {
            try { Host?.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            finally
            {
                try { Data?.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
                finally { Instrument.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            }
            throw;
        }
    }
    internal string DeviceId { get; }
    internal async Task<TestReportJobResult> ArchiveAsync(TestRunResult result, string reports)
    {
        var ids = result.Operations?.Select(o => o.OperationId).ToHashSet() ?? [];
        var calls = Trace.Where(t => ids.Contains(t.OperationId)).ToArray();
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new { result.StationRunId, Calls = calls });
        await using (var writer = Data.BeginArtifact(new(result.StationRunId, TestDataKind.Diagnostic,
            "communication-trace", "application/json"), bytes.Length))
        {
            await writer.WriteAsync(bytes);
            var receipt = await writer.CommitAsync();
            Data.Attach(result.StationRunId, receipt.ArtifactId);
        }
        var target = Path.Combine(reports, result.StationRunId.ToString("N"));
        return await new TestReportService(Data).WriteAsync(result, target, new("power", 1, "模拟电源精度测试"));
    }

    internal async Task ConnectAsync(CancellationToken token = default)
    {
        await Host.Devices.ConnectAsync(DeviceId, token);
        Host.ConfigureStation(new("A", [new("source", DeviceId)]));
        Host.ConfigureStation(new("B", [new("source", DeviceId)]));
    }
    public async ValueTask DisposeAsync()
    {
        try { await Host.DisposeAsync(); }
        finally
        {
            try { await Data.DisposeAsync(); }
            finally { await Instrument.DisposeAsync(); }
        }
    }
}
