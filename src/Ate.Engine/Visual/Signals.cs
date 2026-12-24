using System.Numerics;
using SimpleSharp.SignalProcessing;

namespace Ate.Visual;

public static class Signals
{
    public static bool WaveInput(BlockKind kind) => kind is BlockKind.Filter or BlockKind.Window or BlockKind.Rms or BlockKind.Span or BlockKind.Spectrum
        or BlockKind.Mean or BlockKind.Minimum or BlockKind.Maximum or BlockKind.StdDev or BlockKind.CrossingFrequency or BlockKind.DutyCycle;
    public static string OutputUnit(BlockKind kind, string sourceUnit) => kind switch
    {
        BlockKind.Spectrum or BlockKind.CrossingFrequency => "Hz",
        BlockKind.DutyCycle => "%",
        _ => sourceUnit
    };
    public static bool HasInput(BlockKind kind) => kind is not (BlockKind.Capture or BlockKind.Group or BlockKind.Break or
        BlockKind.Wait or BlockKind.Read or BlockKind.Sweep or BlockKind.Retest or BlockKind.Constant or BlockKind.Continue or BlockKind.Repeat
        or BlockKind.Parallel or BlockKind.Cleanup or BlockKind.Inspection or BlockKind.Channel or BlockKind.Component);

    // Both the inspector and the compiler see only the current scope and its enclosing containers.
    public static bool Accepts(Block b, Block input, IReadOnlyCollection<string> scope)
    {
        if (!HasInput(b.Kind) || !scope.Contains(input.Parent) || input.Wave != WaveInput(b.Kind)) return false;
        if (b.Kind == BlockKind.Call) return input.Kind == BlockKind.Group && !scope.Contains(input.Id);
        if (!input.HasOutput || input.Loop && !scope.Contains(input.Id)) return false;
        return b.Kind switch
        {
            BlockKind.IfFail or BlockKind.IfPass => input.Judge,
            BlockKind.ConvertUnit => ScalarMath.Factor(input.Unit, b.Unit) != null,
            BlockKind.Device => b.Action is { Result: "" } && b.Unit != "" && b.Unit == input.Unit,
            BlockKind.Panel => b.Panel?.Operation == PanelOperation.Enter && b.Unit == input.Unit,
            BlockKind.Check or BlockKind.Supply or BlockKind.Load or BlockKind.Gain or BlockKind.Report or BlockKind.Absolute
                or BlockKind.IfInside or BlockKind.IfOutside => b.Unit == input.Unit,
            _ => true
        };
    }

    public static Block[] Candidates(VisualProject project, Block target)
    {
        var scope = new HashSet<string> { "", target.Parent };
        var prior = project.Blocks.TakeWhile(b => b.Id != target.Id).ToArray();
        foreach (var b in prior.Reverse())
            if (scope.Contains(b.Id)) scope.Add(b.Parent);
        return prior.Where(b => Accepts(target, b, scope)).ToArray();
    }

    internal sealed record Signal(double[] Values, double PeriodMs, string Unit, double StartMs = 0);

    public static IEnumerable<(string Key, string Unit)> Sources(VisualProject project)
    {
        foreach (var table in project.Tables ?? [])
            foreach (var field in table.Type.VisibleFields.Where(f => f.Type.Trace && f.Type.TimeAxis))
                foreach (var row in table.Rows.Items)
                    if (row.Fields.GetValueOrDefault(field.Key)?.Text is { } reference)
                        yield return (reference,field.Type.Unit);
        foreach (var row in (project.InspectionPlan()?.Cases ?? []).Where(r => !r.Ordinal && r.Count > 1))
            foreach (var m in row.Capture?.Mapping ?? [])
                yield return (row.Id + "/" + m.Channel, PcsCapture.Channels[m.Channel]);
    }

    internal static Signal Wave(VisualProject project, Block b, Signal? input = null, CancellationToken token = default)
    {
        if (b.Kind == BlockKind.Capture)
        {
            if (b.Sampling is not { } sampling)
                return new(Enumerable.Range(0, 64).Select(i => b.Value * Math.Sin(Math.Tau * 4 * i / 64)).ToArray(), 1000d / 64, "V");
            sampling.Validate();
            double[] values = new double[sampling.Count];
            double omega = Math.Tau * sampling.Hertz * sampling.PeriodMs / 1000;
            for (int i = 0; i < values.Length; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                values[i] = b.Value * Math.Sin(omega * i);
            }
            return new(values,sampling.PeriodMs,"V");
        }
        if (b.Kind == BlockKind.Channel)
        {
            string[] key = b.Values.Split('/');
            if (key.Length == 3)
            {
                var series = Components.RecordSet.Read(project.Tables ?? [],b.Values,token,null);
                if (series.PeriodMs == null || series.HasOriginalTimes)
                    throw new InvalidDataException("此运算要求固定采样周期，原始时间戳记录请使用记录表窗口统计");
                return new(Enumerable.Range(0,series.Count).Select(i => series[i]).ToArray(),series.PeriodMs.Value,b.Unit,series.Start);
            }
            var row = project.InspectionPlan()?.Cases.FirstOrDefault(r => r.Id == key[0]);
            if (key.Length != 2 || row?.Capture == null || row.Ordinal || row.Count < 2)
                throw new InvalidDataException("请选择有时序记录的工况与通道");
            return new(row.Capture.Unpack(row, token).Channel(key[1]), row.PeriodMs, b.Unit);
        }
        if (input == null) throw new InvalidDataException("请连接波形源");
        var samples = input.Values;
        if (b.Kind == BlockKind.Window)
        {
            int start = (int)Math.Ceiling(b.Low / input.PeriodMs - 1e-9);
            int end = (int)Math.Ceiling(b.High / input.PeriodMs - 1e-9);
            if (start < 0 || end > samples.Length || end <= start)
                throw new InvalidDataException("截取范围超出上游波形或不含采样点");
            return input with { Values = samples[start..end], StartMs = input.StartMs + start * input.PeriodMs };
        }
        if (b.Kind != BlockKind.Filter) throw new InvalidDataException("未知波形操作");
        return input with { Values = samples.Select((x, i) =>
            (samples[(i + samples.Length - 1) % samples.Length] + x + samples[(i + 1) % samples.Length]) / 3).ToArray() };
    }

    internal const string StatisticsVersion = "scaled-statistics/1";
    internal static bool Statistical(BlockKind kind) => kind is BlockKind.Rms or BlockKind.Span or
        BlockKind.Minimum or BlockKind.Maximum or BlockKind.Mean or BlockKind.StdDev;

    internal static double Measure(BlockKind kind, Signal signal, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (kind == BlockKind.Spectrum) return PeakFrequency(signal, token);
        var accumulator = new SampleStatisticsAccumulator();
        var samples = signal.Values;
        for (int i = 0; i < samples.Length; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            // Execution requires a complete waveform. Offline review may skip missing values.
            if (!double.IsFinite(samples[i])) throw new InvalidDataException("波形含无效样点");
            accumulator.Add(samples[i]);
        }
        var stats = accumulator.Snapshot;
        if (kind is BlockKind.CrossingFrequency or BlockKind.DutyCycle)
        {
            var timing = WaveTiming.Measure(samples, 1000 / signal.PeriodMs, stats, token)
                ?? throw new InvalidDataException("频率与占空比测量需要至少两个完整的上升沿周期");
            return kind == BlockKind.CrossingFrequency ? timing.FrequencyHz : timing.DutyCyclePercent;
        }
        double? result = kind switch
        {
            BlockKind.Rms => stats.Rms,
            BlockKind.Span => stats.PeakToPeak,
            BlockKind.Minimum => stats.Minimum,
            BlockKind.Maximum => stats.Maximum,
            BlockKind.Mean => stats.Mean,
            BlockKind.StdDev => stats.PopulationStandardDeviation,
            _ => throw new InvalidDataException("不支持的波形分析")
        };
        return result is double value && double.IsFinite(value) ? value :
            throw new InvalidDataException("没有有效样点或统计结果超出数值范围");
    }

    internal static Signal? Preview(VisualProject project, Block selected)
    {
        var chain = new Stack<Block>();
        var node = selected;
        var disabled = project.DisabledSteps();
        while (true)
        {
            if (disabled.Contains(node.Id)) return null;
            if (node.Wave) chain.Push(node);
            if (node.Kind is BlockKind.Channel or BlockKind.Capture) break;
            if (!WaveInput(node.Kind) || node.Input == "") return null;
            node = project.Blocks.Single(x => x.Id == node.Input);
        }
        Signal? signal = null;
        foreach (var b in chain) signal = Wave(project, b, signal);
        return signal;
    }

    private static double PeakFrequency(Signal signal, CancellationToken token)
    {
        if (signal.Values.Length < FourierSpectrum.MinimumSamples) throw new InvalidDataException("频谱分析至少需要 8 点");
        int size = Math.Min(FourierSpectrum.MaximumSamples, 1 << BitOperations.Log2((uint)signal.Values.Length));
        var spectrum = FourierSpectrum.Analyze(signal.Values.AsSpan(0, size), 1000 / signal.PeriodMs, SpectrumWindow.Rectangular, token: token);
        var amplitudes = spectrum.Amplitudes.Span;
        int bin = 0;
        double peak = 0;
        for (int i = 1; i < amplitudes.Length; i++)
            if (amplitudes[i] > peak) { peak = amplitudes[i]; bin = i; }
        return bin * spectrum.Resolution;
    }
}
