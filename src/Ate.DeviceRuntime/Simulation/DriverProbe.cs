using System.Collections.Concurrent;
using System.Diagnostics;
using Ate.Devices;
using Ate.Scripts;
using SimpleSharp.TestEngine;

namespace Ate.Simulation;

internal enum DriverView { Redacted, Text, Hex }

/// <summary>Lives only for the local method invocation. Never attached to a station or a run archive.</summary>
internal sealed class DriverMonitor(DriverView view, DebugPoint? debug)
{
    private readonly ConcurrentQueue<string> _lines = new();
    internal DebugPoint? Debug => debug;
    internal string Text => string.Join("\n", _lines);

    internal void Diagnose(Exception error)
    {
        // Script exceptions can contain echoed response bytes. Keep only the source location by default.
        string detail = view == DriverView.Redacted ? error.GetType().Name : error.Message;
        if (view == DriverView.Redacted)
        {
            var location = System.Text.RegularExpressions.Regex.Match(error.Message,
                @"plugin:[a-z0-9-]{1,32}/[a-z]+\.js:\d+:\d+");
            if (location.Success) detail += "    " + location.Value;
        }
        _lines.Enqueue("驱动诊断    " + detail[..Math.Min(detail.Length, 768)]);
    }

    private string Show(byte[] bytes) => view switch
    {
        DriverView.Text => string.Concat(bytes.Take(160).Select(b => b is >= 32 and < 127
            ? ((char)b).ToString() : $"\\x{b:X2}")),
        DriverView.Hex => Convert.ToHexString(bytes.AsSpan(0, Math.Min(160, bytes.Length))),
        _ => bytes.Length + " B"
    };

    internal async Task<byte[]> Exchange(byte[] request, Func<Task<byte[]>> reply)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            var response = await reply();
            var elapsed = Stopwatch.GetElapsedTime(start);
            _lines.Enqueue($"TX  {Show(request)}" + (response.Length == 0 ? "" : $"    RX  {Show(response)}") +
                $"    {elapsed.TotalMilliseconds:0.000} ms");
            return response;
        }
        catch
        {
            _lines.Enqueue($"模拟通信未完成    {Stopwatch.GetElapsedTime(start).TotalMilliseconds:0.000} ms");
            throw;
        }
    }
}

internal sealed record ProbeReport(bool Passed, string Summary, string Log, TestRunResult? Result = null,
    bool Isolated = false, bool Enabled = false);

/// <summary>A single simulator, an explicit local draft and a typed method. The project executor never obtains this grant.</summary>
internal sealed class DriverProbe(DriverDraft draft) : ITestEngineExtension, ITestStep
{
    public TestExtensionId Identity => new("ate.method-probe", 1);
    private const string Step = "probe.invoke";
    public void Register(TestExtensionBuilder builder)
    {
        var method = draft.Primitive.Method;
        builder.RegisterStep(new(Step, 1, method.Inputs, method.Outputs, () => this)
        {
            RequiredDeviceInterfaces = new Dictionary<string, TestContractId> { ["device"] = draft.Interface }
        });
    }

    public async Task<TestStepOutput> ExecuteAsync(TestStepContext context, CancellationToken token)
    {
        if (draft.Primitive.Protect)
            await context.RegisterCleanupAsync("device-off",
                (cleanup, cancel) => draft.Domain.Cleanup!("device", cleanup, cancel), maximumDeviceOperations: 2);
        var values = await context.DeviceAsync("device", draft.Method, context.Inputs, token);
        return new(values);
    }

    private TestPlanDefinition Plan()
    {
        var arguments = draft.Primitive.Arguments(draft.Input, draft.Settings)
            .ToDictionary(p => p.Key, p => new TestBinding(TestBindingSource.Literal, p.Value));
        return new()
        {
            Id = "driver-check", RetainResourcesForRun = true,
            Main = new() { Id = "call", TypeId = Step, Arguments = arguments, Timeout = TimeSpan.FromMinutes(5) }
        };
    }

    internal async Task<ProbeReport> RunAsync(string storage, bool connectOnly, CancellationToken token,
        DriverView view = DriverView.Redacted, DebugPoint? debug = null)
    {
        var driver = draft.Check();
        var monitor = new DriverMonitor(view, debug);
        var device = new BoundDevice("A", "device", "sim.probe", "sim.probe", driver, draft.Link);
        token.ThrowIfCancellationRequested();
        var clock = Stopwatch.StartNew();
        await using var batch = new SimulationBatch([device], monitor);
        var registry = TestRegistry.Create(draft.Domain.Extension, batch, this);
        var plan = registry.Compile(Plan());
        await using var data = new TestDataStore(storage);
        await using var host = new TestEngineHost(registry, data);
        try { await batch.ConnectAsync(host, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (monitor.Text.Length == 0) monitor.Diagnose(error);
            return new(false, "连接未完成，请核对模拟身份、通信和驱动。", monitor.Text);
        }
        if (connectOnly)
            return new(true, $"已核验 {draft.Domain.Title} 驱动和连接，断开模拟会话。", monitor.Text);
        host.ConfigureStation(new("A", [new("device", device.Id)]));
        batch.Select(device);
        var ticket = host.Submit("A", "driver-probe", plan, cancellationToken:token);
        var result = await ticket.Completion;
        string? resource = host.Devices.Snapshot().Single(d => d.Id == device.Id).ResourceKey;
        bool isolated = host.Resources.Snapshot().Single(r => r.Key == resource).Quarantined;
        bool ok = !isolated && !batch.AnyEnabled && result.State == TestRunState.Completed && result.EvidenceComplete;
        string details = string.Join("    ", result.Outputs.Select(p => p.Key + " = " + Value(p.Value)));
        var summary = ok ? $"{draft.Method}    {details}    已完成" :
            isolated ? "设备已隔离，请检查通信和关断记录。" : $"调试未完成    {result.State}";
        string errors = string.Join("\n", result.Errors.Take(2));
        string log = string.Join("\n", new[] { monitor.Text, errors[..Math.Min(500, errors.Length)],
            $"设备操作 {result.Operations?.Count ?? 0} 次    总用时 {clock.Elapsed.TotalMilliseconds:0.0} ms" }
            .Where(s => s.Length != 0));
        return new(ok, summary, log, result, isolated, batch.AnyEnabled);
    }

    private static string Value(TestValue value) => value.Kind switch
    {
        TestValueKind.Boolean => value.Boolean ? "true" : "false",
        TestValueKind.Number => $"{value.Number:0.######} {value.Unit}",
        TestValueKind.Text => value.Text!,
        TestValueKind.Array => $"{value.Items.Count} 点  " + string.Join(" · ", value.Items.Take(3).Select(Value)) +
            (value.Items.Count > 3 ? " …" : ""),
        TestValueKind.Record => string.Join("    ", value.Fields.Select(p => p.Key + " = " + Value(p.Value))),
        _ => throw new InvalidDataException("当前接口不支持该返回值。")
    };
}
