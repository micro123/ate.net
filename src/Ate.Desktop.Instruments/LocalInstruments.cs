using Ate.Devices;
using Ate.Instruments;
using Ate.Instruments.Fy3900;
using Ate.Instruments.Zus;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Communication;

namespace Ate.Desktop;

// This class and its connections exist only in the two interactive desktop hosts.
// A project supplies typed method arguments, never an endpoint or a command string.
internal sealed class LocalInstruments : ILocalEquipment
{
    private readonly CommunicationServiceProfile? _serial;
    private readonly ZusScope? _scope;
    private Fy3900Panel? _panel;
    private ZusStatus? _status;
    private string _generatorError = "未连接双通道信号源", _scopeError = "未连接示波器";
    internal Action<string>? Notify;
    internal string Generator => _panel?.Output.Identity.ReportedModel ?? _generatorError;
    internal string Recorder => _status?.Model ?? _scopeError;
    internal ZusStatus? Status => _status;
    internal Fy3900Panel? Panel => _panel;

    private LocalInstruments(CommunicationServiceProfile? serial, ZusScope? scope) => (_serial,_scope) = (serial,scope);

    internal static async Task<LocalInstruments> InspectAsync(CommunicationServiceProfile? serial, ZusScope? scope, CancellationToken token)
    {
        var target = new LocalInstruments(serial,scope);
        if (serial != null)
        {
            try
            {
                var panel = await Fy3900Sweep.InspectAsync(serial,token);
                if (panel.Output.Identity.BandMHz != 30)
                    throw new InvalidDataException("仅适配 FY3900 系列 30 MHz 档。");
                panel.Settings.Validate();
                if (panel.Duty1 is < 10 or > 90 || panel.Duty2 is < 10 or > 90)
                    throw new InvalidDataException("信号源占空比须在 10% 至 90% 之间。");
                target._panel = panel;
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                target._generatorError = InstrumentMessages.Generator(error);
            }
        }
        if (scope != null)
        {
            try { target._status = await scope.ProbeAsync(token); }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                target._scopeError = InstrumentMessages.Scope(error);
            }
        }
        token.ThrowIfCancellationRequested();
        return target;
    }

    internal Dictionary<string,string> Problems(VisualProject project, TestRequirements requirements)
    {
        var errors = new Dictionary<string,string>();
        foreach (var role in requirements.Devices)
        foreach (var b in role.Steps)
        {
            var domain = role.Role.Driver.Domain;
            if (project.Composition?.Find(role.Role.Id) != null)
            {
                errors[b.Id] = "当前本机适配不支持组合设备绑定";
                continue;
            }
            if (domain == SignalDomains.Generator)
            {
                if (_panel == null) errors[b.Id] = _generatorError;
                else
                {
                    try { Settings(b.Settings!.Fields).Validate(); }
                    catch (InvalidDataException e) { errors[b.Id] = e.Message; }
                }
            }
            else if (domain == SignalDomains.Recorder)
            {
                string channel = b.Settings!.Fields["channel"].Text!;
                if (_status == null) errors[b.Id] = _scopeError;
                else if (_status.RunMode is not ("RUN" or "未知")) errors[b.Id] = "请在示波器上启动采集";
                else if (!_status.Channels.Any(c => "CH" + c.Number == channel && c.Enabled && c.Coupling == "DC"))
                    errors[b.Id] = channel + " 需开启并使用 DC 耦合";
            }
            else errors[b.Id] = "缺少 " + domain.Title + " 的本机适配";
        }
        foreach (var b in project.Blocks.Where(b => b.Kind is BlockKind.Supply or BlockKind.Load or BlockKind.Read
            or BlockKind.Retest or BlockKind.Capture or BlockKind.Panel or BlockKind.Inspection or BlockKind.Probe or BlockKind.Channel))
            errors[b.Id] = b.Title + " 属于仿真或记录回放";
        return errors;
    }

    private static SignalPair Settings(IReadOnlyDictionary<string, TestValue> inputs)
    {
        SignalSetting Output(int n) => new(inputs["wave"+n].Text switch
        {
            "sine" => Shape.Sine, "rectangle" => Shape.Rectangle, _ => throw new InvalidDataException("未知波形。")
        }, checked((int)inputs["hz"+n].Number), (decimal)inputs["vpp"+n].Number);
        return new(Output(1),Output(2));
    }

    public string Transport(BoundDevice device) => device.Driver.Domain == SignalDomains.Generator ? "serial" : "tcp";

    public void CheckRoles(IReadOnlyList<DeviceRole> roles)
    {
        if (roles.DistinctBy(r => r.Driver.Interface).Count() != roles.Count)
            throw new InvalidDataException("同一台本机仪器不能分配给多个角色。请缩小执行范围或调整工程角色。");
        bool generator = roles.Any(r => r.Driver.Domain == SignalDomains.Generator);
        bool recorder = roles.Any(r => r.Driver.Domain == SignalDomains.Recorder);
        if (generator && _panel == null) throw new InvalidDataException(_generatorError);
        if (recorder && _status == null) throw new InvalidDataException(_scopeError);
        if (generator && recorder && _status!.Channels.Count(c => c.Number is 3 or 4 && c.Enabled && c.Coupling == "DC") != 2)
            throw new InvalidDataException("切换双路输出前需要 CH3 和 CH4 同时开启并使用 DC 耦合。");
    }

    public IDeviceBatch Prepare(IReadOnlyList<BoundDevice> bindings)
    {
        if (bindings.Count == 0 || bindings.Any(b => b.Composite != null || b.Driver.Language != "C#" ||
                b.Driver.Domain != SignalDomains.Generator && b.Driver.Domain != SignalDomains.Recorder) ||
            bindings.DistinctBy(b => b.Driver.Interface).Count() != bindings.Count)
            throw new InvalidDataException("本机可绑定一台双通道信号源和一台示波器，请核对角色。");
        var live = new Run(this, bindings.Any(b => b.Driver.Domain == SignalDomains.Recorder));
        return new SimulationBatch(bindings) { OpenLocal = live.OpenAsync };
    }

    private sealed class Run(LocalInstruments target, bool recording)
    {
        private SignalPair? _active;
        private readonly ZusScope? _scope = target._scope;
        private readonly ZusStatus? _status = target._status;
        private readonly Fy3900Panel? _initial = target._panel;

        internal async Task<ITestDeviceSession> OpenAsync(BoundDevice device, WaveBuffers buffers, CancellationToken token)
        {
            if (device.Driver.Domain == SignalDomains.Generator)
            {
                if (_initial == null) throw new InvalidDataException("未连接信号源。");
                var session = await Fy3900Sweep.BeginAsync(target._serial!, _initial, token);
                return new Source(this, session, _initial.Output.Identity.ReportedModel);
            }
            await CheckScope(token);
            return new RecorderSession(this, device, buffers, _status!);
        }

        private async Task CheckScope(CancellationToken token)
        {
            if (_scope == null || _status == null) throw new InvalidDataException("未连接示波器。");
            var current = await _scope.ProbeAsync(token);
            if (current.PhysicalId != _status.PhysicalId || current.Firmware != _status.Firmware ||
                current.RunMode != _status.RunMode || current.SampleRateHz != _status.SampleRateHz ||
                current.Depth != _status.Depth || current.SecondsPerDivision != _status.SecondsPerDivision ||
                !current.Channels.SequenceEqual(_status.Channels))
                throw new InvalidDataException("连接后示波器或面板设置已变化，请重新检查。");
        }

        private void CheckCapture(ZusCapture capture, int channel)
        {
            if (capture.PhysicalId != _status!.PhysicalId || capture.Channel.Number != channel ||
                capture.RunMode != _status.RunMode || capture.Channel.Coupling != "DC" ||
                capture.Waveform.Unit != "V" || capture.Waveform.Samples.Length > DeviceSampling.MaxNative)
                throw new InvalidDataException($"CH{channel} 身份、耦合、运行状态或采样量不符合预检。每条波形上限 100 万点。");
        }

        private async Task CheckInitial(CancellationToken token)
        {
            var pair = await _scope!.CapturePairAsync(3, 4, token:token);
            Check(3, pair.First, _initial!.Settings.Afg1, _initial.Duty1);
            Check(4, pair.Second, _initial.Settings.Afg2, _initial.Duty2);
            void Check(int ch, ZusCapture capture, SignalSetting setting, decimal duty)
            {
                CheckCapture(capture,ch);
                var wave = capture.Waveform;
                var stats = wave.Statistics;
                double volts = (double)setting.Vpp;
                bool sine = setting.Wave == Shape.Sine;
                double expectedDuty = sine ? 50 : (double)duty;
                if (wave.Samples.Length / wave.SampleRateHz * setting.Hertz < 5 || wave.SampleRateHz < 40 * setting.Hertz ||
                    WaveTiming.Measure(wave.Samples.Span, wave.SampleRateHz, stats, token) is not { } t ||
                    Math.Abs(t.FrequencyHz / setting.Hertz - 1) > .01 || Math.Abs(t.DutyCyclePercent - expectedDuty) > 2 ||
                    Math.Abs(stats.PeakToPeak!.Value / volts - 1) > (sine ? .10 : .20) ||
                    Math.Abs(stats.Rms!.Value * (sine ? 2 * Math.Sqrt(2) : 2) / volts - 1) > .07 ||
                    Math.Abs(stats.Mean!.Value / volts - (expectedDuty / 100 - .5)) > .05)
                    throw new InvalidDataException($"CH{ch} 初始波形不符。请核对 AFG1 → CH3、AFG2 → CH4 接线和触发。");
            }
        }

        private async Task Apply(Fy3900Sweep.OutputSession session, SignalPair pair, TestDeviceOperation op, CancellationToken token)
        {
            pair.Validate();
            if (recording)
            {
                await CheckScope(token);
                if (_active == null) await CheckInitial(token);
            }
            await session.ApplyAsync(pair, token, op.CheckDispatch);
            _active = pair;
            target.Notify?.Invoke("双路输出已设置并回读，调试暂停期间保持当前输出。");
        }

        private async Task<ZusWaveform> Read(int channel, TestDeviceOperation op, CancellationToken token)
        {
            var signal = channel switch { 3 => _active?.Afg1, 4 => _active?.Afg2, _ => null };
            for (int attempt=0; attempt<3; attempt++)
            {
                if (attempt > 0) await Task.Delay(350,token);
                var capture = await _scope!.ReadScreenAsync(channel, op.CheckDispatch,token);
                CheckCapture(capture,channel);
                var wave = capture.Waveform;
                if (signal == null) return wave;
                if (wave.Samples.Length / wave.SampleRateHz * signal.Hertz >= 5 && wave.SampleRateHz >= 40 * signal.Hertz &&
                    WaveTiming.Measure(wave.Samples.Span, wave.SampleRateHz, wave.Statistics, token) is { } timing &&
                    Math.Abs(timing.FrequencyHz / signal.Hertz - 1) < .025) return wave;
            }
            throw new InvalidDataException($"CH{channel} 未读取到与新设定匹配的波形，请核对触发和接线。");
        }

        private void Message(string text) => target.Notify?.Invoke(text);

        private sealed class Source(Run run, Fy3900Sweep.OutputSession session, string model) : ITestScopedDeviceSession
        {
            public TestDeviceIdentity Identity { get; } = new("serial:" + model, model,
                new HashSet<string> { DualGenerator.Configure, DualGenerator.Finish }, false);
            public Task<bool> VerifySafeStateAsync(CancellationToken token) => Task.FromResult(!session.Modified);
            public async ValueTask DisposeAsync()
            {
                try { if (session.Modified) await Off(); }
                finally { await session.DisposeAsync(); }
            }
            private async Task Off()
            {
                try { await session.ShutdownAsync(); run.Message("两路已关闭并回读确认。"); }
                catch (Exception error) { run.Message(error.Message); throw; }
            }
            public async Task<IReadOnlyDictionary<string,TestValue>> ExecuteAsync(TestDeviceOperation context, string operation,
                IReadOnlyDictionary<string,TestValue> inputs, CancellationToken token)
            {
                context.CheckDispatch();
                if (operation == DualGenerator.Configure && !context.Cleanup)
                    await run.Apply(session, Settings(inputs), context, token);
                else if (operation == DualGenerator.Finish && context.Cleanup)
                {
                    if (session.Modified && inputs["restore"].Boolean)
                    {
                        try { await session.RestoreAsync(token, context.CheckDispatch); }
                        catch { await Off(); throw; }
                        run.Message("启动前的两路设置已恢复并回读确认。");
                    }
                    else if (session.Modified) await Off();
                }
                else throw new InvalidDataException("信号源操作未获准。");
                return new Dictionary<string,TestValue>();
            }
        }

        private sealed class RecorderSession(Run run, BoundDevice device, WaveBuffers buffers, ZusStatus status) : ITestScopedDeviceSession
        {
            public TestDeviceIdentity Identity { get; } = new(status.PhysicalId,status.Model,
                new HashSet<string> { WaveformRecorder.Read },false);
            public Task<bool> VerifySafeStateAsync(CancellationToken token) => Task.FromResult(true);
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            public async Task<IReadOnlyDictionary<string,TestValue>> ExecuteAsync(TestDeviceOperation context, string operation,
                IReadOnlyDictionary<string,TestValue> inputs, CancellationToken token)
            {
                if (operation != WaveformRecorder.Read || context.Cleanup) throw new InvalidDataException("示波器只允许只读采集。");
                string channel = inputs["channel"].Text!;
                var wave = await run.Read(channel[^1]-'0', context, token);
                return new Dictionary<string,TestValue>
                {
                    ["capture"] = buffers.Store(device, context, channel, wave.Samples.ToArray(), 1 / wave.SampleRateHz)
                };
            }
        }
    }
}
