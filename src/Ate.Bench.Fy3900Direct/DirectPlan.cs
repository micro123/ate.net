using System.Text.Json;
using System.Text.Json.Serialization;
using Ate.Instruments.Fy3900;
using Ate.Instruments.Zus;
using Ate.Visual;
using SimpleSharp.TestEngine.Communication;

namespace Ate.Bench.Fy3900Direct;

public sealed record DirectSnapshot(Fy3900Panel Generator, ZusStatus Scope, ZusPair Pair);
public sealed record DirectBaseline(SignalPair Settings, decimal Duty1, decimal Duty2);
public enum DirectStage { Switching, Measuring, Measured, Restoring, Restored }
public sealed record DirectProgress(DirectStage Stage, int Group, ZusPair? Pair = null, DirectReading[]? Readings = null);

public sealed record DirectPlan(double FrequencyPercent, double RmsPercent, double DutyPoints, double SineSpanPercent,
    double RectangleSpanPercent, SignalPair[] Groups)
{
    // Earlier recordings omitted their fixed baseline. Live restoration always uses the fresh panel snapshot.
    private static readonly DirectBaseline Legacy = new(new(new(Shape.Sine, 10000, 5), new(Shape.Rectangle, 10000, 5)), 50, 15);
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DirectBaseline? Initial { get; init; }
    [JsonIgnore] public DirectBaseline Baseline => Initial ?? Legacy;

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<Shape>(allowIntegerValues: false) }
    };

    public static DirectPlan Default()
    {
        using var source = typeof(DirectPlan).Assembly.GetManifestResourceStream("direct.json")!;
        return Read(source);
    }

    public static DirectPlan Load(string path)
    {
        using var source = File.OpenRead(path);
        if (source.Length > 16_384) throw new InvalidDataException("直连方案过大。");
        return Read(source);
    }

    private static DirectPlan Read(Stream source)
    {
        var plan = JsonSerializer.Deserialize<DirectPlan>(source, Json)
            ?? throw new InvalidDataException("直连方案为空。");
        plan.Validate();
        return plan;
    }

    public DirectPlan Bind(Fy3900Panel panel)
    {
        if (panel.Output.Identity.BandMHz != 30)
            throw new InvalidDataException("此直连方案仅适用于 FY3900 系列 30 MHz 档。");
        var bound = this with { Initial = new(panel.Settings, panel.Duty1, panel.Duty2) };
        bound.Validate();
        return bound;
    }

    public void Validate()
    {
        if (Groups is not { Length: >= 1 and <= 8 } || Groups.Any(g => g == null) ||
            FrequencyPercent is not (> 0 and <= 2) || RmsPercent is not (> 0 and <= 15) ||
            DutyPoints is not (> 0 and <= 5) || SineSpanPercent is not (> 0 and <= 20) ||
            RectangleSpanPercent is not (> 0 and <= 25))
            throw new InvalidDataException("测试组数或判定容差超出直连工程范围。");
        var used = new List<int>();
        if (Initial is { } initial)
        {
            if (initial.Settings == null || initial.Duty1 is < 10 or > 90 || initial.Duty2 is < 10 or > 90)
                throw new InvalidDataException("两路初始信号须可恢复，占空设定应在 10% 至 90% 之间。");
            initial.Settings.Validate();
            var (a, b) = initial.Settings;
            if (a.Wave == b.Wave && Math.Abs(a.Hertz - b.Hertz) < .05 * Math.Max(a.Hertz, b.Hertz))
                throw new InvalidDataException("请让两路初始波形不同或频率至少相差 5%，以便识别错接。");
            used.Add(a.Hertz);
            used.Add(b.Hertz);
        }
        foreach (var group in Groups)
        {
            group.Validate();
            foreach (var s in new[] { group.Afg1, group.Afg2 })
            {
                if (used.Any(f => Math.Abs(f - s.Hertz) < .05 * Math.Max(f, s.Hertz)))
                    throw new InvalidDataException($"测试频点 {s.Hertz / 1000.0:0.###} kHz 与初始或其他频点过近，至少需相隔 5% 以识别旧帧。");
                used.Add(s.Hertz);
            }
        }
    }

    public void CheckPreview(ZusPair pair, WaveTiming? first, WaveTiming? second)
    {
        var failures = new List<string>();
        Check(3, Baseline.Settings.Afg1, pair.First.Waveform, first);
        Check(4, Baseline.Settings.Afg2, pair.Second.Waveform, second);
        if (failures.Count != 0)
            throw new InvalidDataException("初始波形不符，请核对接线和触发。 " + string.Join("    ", failures));

        void Check(int input, SignalSetting setting, ZusWaveform wave, WaveTiming? timing)
        {
            if (timing == null) throw new InvalidDataException($"CH{input} 没有足够的有效周期。");
            var failed = Checks(input, setting, wave, timing.Value).Where(c => !c.Passed).Select(c => c.Name).ToArray();
            if (failed.Length != 0) failures.Add($"CH{input} " + string.Join("、", failed));
        }
    }

    internal sealed record Check(string Key, string Name, BlockKind Kind, string Unit, double Value, double Low, double High)
    {
        internal bool Passed => Value >= Low && Value <= High;
    }

    internal Check[] Checks(int input, SignalSetting setting, ZusWaveform wave, WaveTiming timing)
    {
        if (wave.Unit != "V" || wave.Samples.Length > 2_000_000 ||
            wave.Samples.Length / wave.SampleRateHz * setting.Hertz < 5 || wave.SampleRateHz < 40 * setting.Hertz)
            throw new InvalidDataException($"CH{input} 需要 5 个以上周期、每周期至少 40 点、每路至多 200 万点的电压波形。");
        var checks = new List<Check>(5);
        bool sine = setting.Wave == Shape.Sine;
        double volts = (double)setting.Vpp;
        double duty = sine ? 50 : (double)(input == 3 ? Baseline.Duty1 : Baseline.Duty2);
        double expectedRms = volts / (sine ? 2 * Math.Sqrt(2) : 2);
        var stats = wave.Statistics;
        Add("freq", "频率", BlockKind.CrossingFrequency, "Hz", timing.FrequencyHz, setting.Hertz,
            setting.Hertz * FrequencyPercent / 100);
        Add("span", "峰峰值", BlockKind.Span, "V", stats.PeakToPeak!.Value, volts,
            volts * (sine ? SineSpanPercent : RectangleSpanPercent) / 100);
        Add("rms", "有效值", BlockKind.Rms, "V", stats.Rms!.Value, expectedRms, expectedRms * RmsPercent / 100);
        Add("duty", "正占空比", BlockKind.DutyCycle, "%", timing.DutyCyclePercent, duty, DutyPoints);
        Add("mean", "平均值", BlockKind.Mean, "V", stats.Mean!.Value, volts * (duty / 100 - .5), volts * .05);
        return [..checks];

        void Add(string key, string name, BlockKind kind, string unit, double measured, double expected, double tolerance) =>
            checks.Add(new(key, name, kind, unit, measured, Math.Round(expected - tolerance, 4), Math.Round(expected + tolerance, 4)));
    }

    public void Save(string directory) => Write(directory, "plan.json", this);

    internal void Write(string directory, string name, object value)
    {
        using var target = new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(target, value, Json);
    }

    public static async Task<DirectSnapshot> ReadAsync(CommunicationServiceProfile profile, ZusScope scope, CancellationToken token)
    {
        Fy3900Panel panel;
        try { panel = await Fy3900Sweep.InspectAsync(profile, token); }
        catch (Exception error) when (error is not (OperationCanceledException or InvalidDataException))
        {
            throw new IOException("信号源读取失败，请核对串口和设备占用。 " + error.GetBaseException().Message, error);
        }
        var status = await scope.ProbeAsync(token);
        if (status.RunMode is not ("RUN" or "未知") ||
            status.Channels.Skip(2).Any(ch => !ch.Enabled || ch.Coupling != "DC"))
            throw new InvalidDataException("请先确认示波器运行、CH3 和 CH4 已开启且为 DC 耦合。");
        return new(panel, status, await Capture(scope, status, token));
    }

    private static async Task<ZusPair> Capture(ZusScope scope, ZusStatus status, CancellationToken token)
    {
        var pair = await scope.CapturePairAsync(3, 4, token:token);
        if (!Valid(pair.First, 3) || !Valid(pair.Second, 4))
            throw new InvalidDataException("示波器身份、运行状态、通道、耦合或测量单位与预检不符。");
        return pair;

        bool Valid(ZusCapture reading, int channel) => reading.PhysicalId == status.PhysicalId &&
            reading.RunMode == status.RunMode && reading.Channel.Number == channel &&
            reading.Channel.Coupling == "DC" && reading.Waveform.Unit == "V";
    }

    public async Task<DirectReplay> AcquireAsync(CommunicationServiceProfile profile, ZusScope scope, string directory,
        CancellationToken token, DirectSnapshot? preview = null, Action<DirectProgress>? progress = null)
    {
        Validate();
        var recipe = this with { Groups = [..Groups] };
        var (original, status, baseline) = await ReadAsync(profile, scope, token);
        if (preview != null && (preview.Generator != original || preview.Scope.PhysicalId != status.PhysicalId ||
            preview.Scope.Firmware != status.Firmware || preview.Scope.RunMode != status.RunMode ||
            preview.Scope.Depth != status.Depth || preview.Scope.SampleRateHz != status.SampleRateHz ||
            preview.Scope.SecondsPerDivision != status.SecondsPerDivision ||
            !preview.Scope.Channels.Skip(2).SequenceEqual(status.Channels.Skip(2))))
            throw new InvalidDataException("连接后仪器或面板设置已变化，未写入。请重新连接并读取。");

        var bound = recipe.Bind(original);
        var replay = new DirectReplay(bound, directory);
        Directory.CreateDirectory(directory);
        bound.Save(directory);
        Write(directory, "initial.json", new { Generator = original, Scope = status });
        await Record(0, original.Settings, baseline, token);
        if (replay.Results.Any(r => !r.Passed))
            throw new InvalidDataException("初始测量不符，未修改信号源。请核查接线、通道和触发。");

        progress?.Invoke(new(DirectStage.Switching, 1));
        var restored = await Fy3900Sweep.RunAsync(profile, original, bound.Groups, async (index, panel, ct) =>
        {
            int group = index + 1;
            progress?.Invoke(new(DirectStage.Measuring, group));
            Write(directory, $"group-{group}.json", panel);
            var target = panel.Settings;
            // Never retry a generator command. A running adapter can still return the previous screen.
            for (int attempt = 0; attempt < 3; ++attempt)
            {
                await Task.Delay(350, ct);
                var pair = await Capture(scope, status, ct);
                if (!Matches(pair.First, target.Afg1) || !Matches(pair.Second, target.Afg2)) continue;
                await Record(group, target, pair, ct);
                progress?.Invoke(group == bound.Groups.Length ? new(DirectStage.Restoring, 0) : new(DirectStage.Switching, group + 1));
                return;
            }
            throw new InvalidDataException($"第 {group} 组未读到匹配的新波形，请检查接线和触发。");

            bool Matches(ZusCapture capture, SignalSetting expected)
            {
                var wave = capture.Waveform;
                return WaveTiming.Measure(wave.Samples.Span, wave.SampleRateHz, wave.Statistics, ct) is { } timing &&
                    Math.Abs(timing.FrequencyHz / expected.Hertz - 1) < .025;
            }
        }, token);
        progress?.Invoke(new(DirectStage.Restored, 0));
        Write(directory, "restored.json", restored);
        return replay;

        async Task Record(int group, SignalPair target, ZusPair pair, CancellationToken ct)
        {
            await replay.AddAsync(group, target, pair.First.Waveform, pair.Second.Waveform, ct);
            progress?.Invoke(new(DirectStage.Measured, group, pair, [replay.Results[^2], replay.Results[^1]]));
        }
    }
}
