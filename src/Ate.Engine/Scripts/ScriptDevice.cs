using System.Diagnostics;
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

    public static async Task<VirtualLease> EnterAsync(string name, CancellationToken token, TestInvocation? invocation = null,
        Action<TestInvocation, bool>? waiting = null)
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
            var pending = slot.Gate.WaitAsync(token);
            if (pending.IsCompleted || invocation == null || waiting == null) await pending;
            else
            {
                waiting(invocation, true);
                try { await pending; }
                finally { waiting(invocation, false); }
            }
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

internal sealed class ScriptDevice(Func<ScriptSequence> getSequence, string station) : ITestDeviceProvider
{
    public Task<ITestDeviceSession> OpenAsync(TestDeviceDefinition definition, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult<ITestDeviceSession>(new Session(getSequence, station));
    }

    private sealed class Session(Func<ScriptSequence> getSequence, string station) : ITestDeviceSession
    {
        public TestDeviceIdentity Identity { get; } = new("SIMULATED:js-" + station, "JS virtual bench",
            new HashSet<string> { "exchange" }, Simulation: true);
        public Task<bool> VerifySafeStateAsync(CancellationToken token) => Task.FromResult(true);
        public async Task<IReadOnlyDictionary<string, TestValue>> ExecuteAsync(string operation,
            IReadOnlyDictionary<string, TestValue> inputs, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var sequence = getSequence();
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
