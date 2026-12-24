using Ate.Devices;
using Ate.Instruments;
using SimpleSharp.TestEngine;

namespace Ate.Simulation;

internal static class SignalDomains
{
    private static TestDeviceMethod Apply => DualGenerator.Contract.Methods[0];
    private static TestDeviceMethod Read => WaveformRecorder.Contract.Methods[0];
    internal static readonly DeviceDomain Generator = new("双通道信号源", DualGenerator.Extension, DualGenerator.Contract,
        null, ["C#"], ["memory"], ["none"],
        [new("设置双路输出", Apply, Protect:true)
        {
            Form = new(Apply, new("wave1","通道 1 波形","sine"), new("hz1","通道 1 频率","10000",true),
                new("vpp1","通道 1 峰峰值","5"), new("wave2","通道 2 波形","rectangle"),
                new("hz2","通道 2 频率","15000",true), new("vpp2","通道 2 峰峰值","5"))
            {
                Summary = values => Channel(values,1) + "  /  " + Channel(values,2)
            }
        }], (role, context, token) => Finish(role, context, false, token))
    {
        MinimumRunner=10, TemplateName="dual-generator", FinishOutputs=Finish
    };

    private static string Channel(IReadOnlyDictionary<string,TestValue> fields, int ch)
    {
        string shape = fields["wave" + ch].Text == "sine" ? "正弦" : "矩形";
        double hz = fields["hz" + ch].Number;
        string freq = hz >= 1000 ? $"{hz / 1000:0.###} kHz" : $"{hz:0} Hz";
        return $"{shape} {freq} · {fields["vpp" + ch].Number:0.###} Vpp";
    }

    private static async Task Finish(string role, TestStepContext context, bool restore, CancellationToken token) =>
        await context.DeviceAsync(role, DualGenerator.Finish, new Dictionary<string,TestValue>
            { ["restore"] = TestValue.Bool(restore) }, token);

    internal static readonly DeviceDomain Recorder = new("示波器波形记录", WaveformRecorder.Extension, WaveformRecorder.Contract,
        null, ["C#"], ["memory"], ["none"],
        [new("读取电压波形", Read, "capture")
        {
            Form = new(Read, new FieldEditor("channel","采集通道","CH3"))
                { Summary = inputs => inputs["channel"].Text + " · 设备采样率" },
            Acquisition = v => new(v.Fields["channel"].Text!, 0, 0, "DC", Native:true), NativeWave=true
        }]) { MinimumRunner=10, TemplateName="waveform-recorder" };
}

// Simulation and local adapters use identical contracts and operation receipts.
// Each capture belongs to one admitted device operation and is consumed exactly once.
internal sealed partial class SimulationBatch
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,IReadOnlyDictionary<string,TestValue>> _pairs = new();
    private readonly WaveBuffers _buffers = new();
    internal Func<BoundDevice,WaveBuffers,CancellationToken,Task<ITestDeviceSession>>? OpenLocal { get; init; }

    public DeviceResult TakeWave(BoundDevice device, string receipt, DeviceSampling spec) =>
        _buffers.Take(device, receipt, spec);

    private sealed class SignalSession(SimulationBatch batch, BoundDevice device) : ITestScopedDeviceSession
    {
        public TestDeviceIdentity Identity { get; } = new(device.Id, "SIM-" + device.Driver.Id,
            device.Driver.Domain.Contract.Methods.Select(m => m.Name).ToHashSet(), true);
        public Task<bool> VerifySafeStateAsync(CancellationToken token) => Task.FromResult(true);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<IReadOnlyDictionary<string,TestValue>> ExecuteAsync(TestDeviceOperation operation, string method,
            IReadOnlyDictionary<string,TestValue> inputs, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            operation.CheckDispatch();
            var result = new Dictionary<string,TestValue>();
            switch (method)
            {
                case DualGenerator.Configure:
                    batch._pairs[device.Station] = inputs;
                    break;
                case DualGenerator.Finish when operation.Cleanup:
                    batch._pairs.TryRemove(device.Station, out _);
                    break;
                case WaveformRecorder.Read:
                    var channel = inputs["channel"].Text!;
                    var pair = batch._pairs.GetValueOrDefault(device.Station) ?? SignalDomains.Generator.Primitives[0].Form!.Default.Fields;
                    int index = channel is "CH1" or "CH3" ? 1 : 2;
                    double hz = pair["hz" + index].Number, peak = pair["vpp" + index].Number / 2;
                    bool sine = pair["wave" + index].Text == "sine";
                    const int count = 20_000;
                    double rate = hz * 1000;
                    var samples = new double[count];
                    for (int i=0; i<samples.Length; i++)
                    {
                        double phase = (i % 1000) / 1000d;
                        samples[i] = peak * (sine ? Math.Sin(Math.Tau * phase) : phase < .5 ? 1 : -1);
                    }
                    result["capture"] = batch._buffers.Store(device, operation, channel, samples, 1 / rate);
                    break;
                default: throw new InvalidDataException("不支持的信号设备操作。");
            }
            return Task.FromResult<IReadOnlyDictionary<string,TestValue>>(result);
        }
    }
}
