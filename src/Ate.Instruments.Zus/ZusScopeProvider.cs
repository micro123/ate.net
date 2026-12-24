using SimpleSharp.TestEngine;

namespace Ate.Instruments.Zus;

/// <summary>Explicit host binding for measurement.oscilloscope/1. Programs cannot supply network endpoints.</summary>
public sealed class ZusScopeProvider : ITestEngineExtension
{
    public const string ProviderId = "zus.scope";
    public TestExtensionId Identity => new(ProviderId, 1);
    private readonly Func<string, ZusScope> _resolve;
    private readonly int _first, _second;

    public ZusScopeProvider(Func<string, ZusScope> resolve, int firstChannel = 1, int secondChannel = 2)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        if (firstChannel is < 1 or > 4 || secondChannel is < 1 or > 4 || firstChannel == secondChannel)
            throw new ArgumentException("请将示波器的两个逻辑输入映射到不同的物理通道 1 至 4。");
        (_resolve, _first, _second) = (resolve, firstChannel, secondChannel);
    }

    public void Register(TestExtensionBuilder builder) =>
        builder.ImplementDeviceInterface(ProviderId, 1, Oscilloscope.Contract.Identity, ["capture"], _ => new Provider(this));

    private sealed class Provider(ZusScopeProvider binding) : ITestDeviceProvider
    {
        public async Task<ITestDeviceSession> OpenAsync(TestDeviceDefinition definition, CancellationToken token)
        {
            if (definition.Configuration.Count != 0) throw new InvalidDataException("请在宿主配置示波器连接。");
            var device = await binding._resolve(definition.Id).ConnectAsync(token).ConfigureAwait(false);
            if (device.SupportsRunState) return new Session(device, binding);
            await device.DisposeAsync().ConfigureAwait(false);
            throw new InvalidDataException("此型号无法确认 RUN 状态，请使用 Studio 的示波器采集窗口读取屏幕波形。");
        }
    }

    private sealed class Session(ZusScope.Session device, ZusScopeProvider binding) : ITestScopedDeviceSession
    {
        public TestDeviceIdentity Identity { get; } = new(device.PhysicalId, device.Model,
            new HashSet<string> { "capture" }, Simulation: false);

        public async Task<bool> VerifySafeStateAsync(CancellationToken token)
        {
            // The provider has no output or configuration commands. Require a responsive instrument.
            await device.ModeAsync(token).ConfigureAwait(false);
            return true;
        }

        public async Task<IReadOnlyDictionary<string, TestValue>> ExecuteAsync(TestDeviceOperation context,
            string operation, IReadOnlyDictionary<string, TestValue> inputs, CancellationToken token)
        {
            if (operation != "capture" || context.Method != operation || context.Cleanup)
                throw new InvalidDataException("ZUS 仅提供波形采集。");
            int channel = inputs["channel"].Text switch
            {
                "CH1" => binding._first, "CH2" => binding._second,
                _ => throw new InvalidDataException("标准示波器接口只支持 CH1 和 CH2。")
            };
            var clock = inputs["timebase"].Fields;
            double n = clock["count"].Number, us = clock["interval"].Number;
            if (n != Math.Truncate(n) || n is < 8 or > Oscilloscope.MaximumSamples ||
                us != Math.Truncate(us) || us is < 10 or > 1000)
                throw new InvalidDataException("采样点数和采样间隔必须为接口范围内的整数。");
            var capture = await device.ReadAsync(channel, ZusSource.Screen, token, inputs["coupling"].Text!,
                context.CheckDispatch).ConfigureAwait(false);
            var wave = capture.Waveform;
            if (wave.Unit != "V") throw new InvalidDataException("测试要求电压波形，通道单位应为 V。");

            // Select original samples starting at the first point. Do not invent a rate or interpolate missing samples.
            double stride = wave.SampleRateHz * us / 1_000_000;
            double nearest = Math.Round(stride);
            if (nearest < 1 || Math.Abs(stride - nearest) > 1e-8 || nearest * (n - 1) >= wave.Samples.Length)
                throw new InvalidDataException("当前采样网格或屏幕长度无法满足请求，请调整时基或采样参数。");
            var values = new TestValue[(int)n];
            for (int i = 0; i < values.Length; i++)
            {
                double v = wave.Samples.Span[i * (int)nearest];
                if (v is < -31 or > 31) throw new InvalidDataException("采样超出标准示波器接口的 ±31 V 范围。");
                values[i] = TestValue.Numeric(v, "V");
            }
            return new Dictionary<string, TestValue> { ["samples"] = TestValue.List(values) };
        }

        public ValueTask DisposeAsync() => device.DisposeAsync();
    }
}
