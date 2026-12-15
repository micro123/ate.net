using System.Diagnostics;
using System.Buffers.Binary;
using SimpleSharp.TestEngine;

namespace Ate.Scripts;

internal sealed class VirtualLease : IDisposable
{
    private sealed class Slot { public int References; public readonly SemaphoreSlim Gate = new(1, 1); }
    private static readonly Dictionary<string, Slot> Slots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Slot _slot;
    private readonly string _name;
    internal static int InUse { get { lock (Slots) return Slots.Count; } }
    public double WaitMs { get; private init; }
    private VirtualLease(string name, Slot slot) { _name = name; _slot = slot; }

    public static async Task<VirtualLease> EnterAsync(string name, CancellationToken token)
    {
        Slot slot;
        lock (Slots)
        {
            if (!Slots.TryGetValue(name, out slot!)) Slots[name] = slot = new();
            slot.References++;
        }
        var start = Stopwatch.GetTimestamp();
        try
        {
            await slot.Gate.WaitAsync(token);
            return new(name, slot) { WaitMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds };
        }
        catch { ReleaseReference(name, slot); throw; }
    }

    private static void ReleaseReference(string name, Slot slot)
    {
        lock (Slots)
        {
            if (--slot.References == 0) { Slots.Remove(name); slot.Gate.Dispose(); }
        }
    }

    public void Dispose() { _slot.Gate.Release(); ReleaseReference(_name, _slot); }
}

internal sealed class ScriptDevice(ScriptSequence sequence, string station) : ITestDeviceProvider
{
    public Task<ITestDeviceSession> OpenAsync(TestDeviceDefinition definition, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult<ITestDeviceSession>(new Session(sequence, station));
    }

    private sealed class Session(ScriptSequence sequence, string station) : ITestDeviceSession
    {
        public TestDeviceIdentity Identity { get; } = new("SIMULATED:js-" + station, "JS virtual bench",
            new HashSet<string> { "exchange" }, Simulation: true);
        public Task<bool> VerifySafeStateAsync(CancellationToken token) => Task.FromResult(true);
        public async Task<IReadOnlyDictionary<string, TestValue>> ExecuteAsync(string operation,
            IReadOnlyDictionary<string, TestValue> inputs, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var request = sequence.Next!;
            if (operation != "exchange" || inputs["command"].Text != request.Command ||
                inputs["argument"].Number != request.Argument) throw new InvalidDataException("请求与活动步骤不符。");
            if (request.DelayMs > 0) await Task.Delay(request.DelayMs, token);
            var result = sequence.Worker.Ask(new("exchange", Request: request), token);
            return new Dictionary<string, TestValue> { ["raw"] = TestValue.Numeric(result.Value) };
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal static class ScriptWave
{
    public static async Task<TestValue> WriteAsync(TestStepContext context, double[] samples, double period,
        Route route, string? clock, int firstSample, CancellationToken token)
    {
        if (samples.Length is < 2 or > 1024 || !double.IsFinite(period) || period <= 0 ||
            samples.Any(s => !double.IsFinite(s))) throw new InvalidDataException("波形格式无效。");
        var bytes = new byte[samples.Length * sizeof(double)];
        for (int i = 0; i < samples.Length; i++) BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(i * 8), samples[i]);
        var metadata = new Dictionary<string, TestValue>
        {
            ["channel"] = TestValue.String(route.Channel), ["unit"] = TestValue.String(route.Unit),
            ["samplePeriod"] = TestValue.Numeric(period, "s"), ["sampleCount"] = TestValue.Numeric(samples.Length, "count")
        };
        if (clock != null)
        {
            metadata["clock"] = TestValue.String(clock);
            metadata["firstSample"] = TestValue.Numeric(firstSample, "count");
        }
        await using var writer = context.Data.Begin(TestDataKind.RawDevice, "script-wave", "application/x-float64-le",
            bytes.Length, true, source: "ScriptFloat64LE/v1", metadata: metadata,
            deviceSource: context.ArtifactDeviceSource("bench"));
        await writer.WriteAsync(bytes, token);
        var receipt = await writer.CommitAsync(cancellationToken: token);
        context.Data.Attach(receipt.ArtifactId);
        return TestValue.Artifact(receipt.ArtifactId.ToString());
    }
}
