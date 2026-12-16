using System.Text.Json.Serialization;
using SimpleSharp.TestEngine;

namespace Ate.Visual;

[JsonConverter(typeof(JsonStringEnumConverter<PcsStatistic>))]
public enum PcsStatistic
{
    Mean, Min, Max, AbsMax, Span, Rms, StdDev, Percentile95, Slope, Integral,
    Above, Below, Stable, Hold, TargetError, Envelope, MovingMean, MovingRms
}

public sealed record PcsBandPoint(double AtMs, double Low, double High);

public sealed record PcsRule(string Name, string Channel, PcsStatistic Statistic, double StartMs, double EndMs,
    double? Low = null, double? High = null, double Reference = 0, double Tolerance = 0)
{
    public PcsBandPoint[] Bounds { get; init; } = [];
    public string Label => LabelFor(Statistic);
    public string Unit => OutputUnit(Statistic, Channel);
    internal string Range => Statistic == PcsStatistic.Envelope ? "逐点上下界"
        : Low == null ? High == null ? "仅记录" : $"≤ {High:G6}" : High == null ? $"≥ {Low:G6}" : $"{Low:G6} … {High:G6}";

    public static string OutputUnit(PcsStatistic kind, string channel) => kind switch
    {
        PcsStatistic.Above or PcsStatistic.Below or PcsStatistic.Stable or PcsStatistic.Hold => "ms",
        PcsStatistic.Slope => PcsCapture.Channels[channel] + "/s",
        PcsStatistic.Integral => PcsCapture.Channels[channel] + "·s",
        _ => PcsCapture.Channels[channel]
    };

    public static string LabelFor(PcsStatistic kind) => kind switch
    {
        PcsStatistic.Mean => "均值", PcsStatistic.Min => "最小值", PcsStatistic.Max => "最大值",
        PcsStatistic.AbsMax => "绝对值峰值", PcsStatistic.Span => "峰峰值", PcsStatistic.Rms => "有效值",
        PcsStatistic.StdDev => "总体标准差", PcsStatistic.Percentile95 => "95% 分位", PcsStatistic.Slope => "首尾变化率",
        PcsStatistic.Integral => "矩形积分", PcsStatistic.Above => "首次达到上阈值", PcsStatistic.Below => "首次降至下阈值",
        PcsStatistic.Stable => "持续稳定起点", PcsStatistic.Hold => "最长连续保持", PcsStatistic.TargetError => "最大目标偏差",
        PcsStatistic.Envelope => "最大包络越界量", PcsStatistic.MovingMean => "滑动均值最大值",
        PcsStatistic.MovingRms => "滑动有效值最大值", _ => throw new InvalidDataException("未知统计量")
    };

    internal void Validate(PcsCase c)
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 48 || Name.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(Channel) || !PcsCapture.Channels.ContainsKey(Channel) || !Enum.IsDefined(Statistic) ||
            !double.IsFinite(StartMs) || !double.IsFinite(EndMs) || StartMs < 0 || EndMs <= StartMs || EndMs > c.DurationMs ||
            !double.IsFinite(Low ?? 0) || !double.IsFinite(High ?? 0) || Low > High ||
            !double.IsFinite(Reference) || !double.IsFinite(Tolerance) || Tolerance < 0 || Bounds is not { Length: <= 128 })
            throw new InvalidDataException("检查判据名称、通道、时间窗及上下限");
        if (Statistic == PcsStatistic.TargetError && (Channel != c.TargetChannel || c.Events.Length == 0))
            throw new InvalidDataException("目标偏差需选用时序目标通道并设置事件");
        if (Statistic is PcsStatistic.MovingMean or PcsStatistic.MovingRms &&
            (Reference < c.PeriodMs || Reference > EndMs - StartMs || Math.Abs(Math.IEEERemainder(Reference, c.PeriodMs)) > 1e-7))
            throw new InvalidDataException("滑动窗宽须为采样周期的正整数倍，且不超过统计时间窗");
        if (Statistic != PcsStatistic.Envelope)
        {
            if (Bounds.Length != 0) throw new InvalidDataException("非包络判据不能附带曲线");
            return;
        }
        double previous = -1;
        foreach (var b in Bounds)
        {
            if (b == null || !double.IsFinite(b.AtMs) || !double.IsFinite(b.Low) || !double.IsFinite(b.High) ||
                b.Low > b.High || b.AtMs < 0 || b.AtMs > c.DurationMs || b.AtMs <= previous)
                throw new InvalidDataException("包络时间必须递增，下限不能超过上限");
            previous = b.AtMs;
        }
        if (Bounds.Length < 2 || Bounds[0].AtMs > StartMs || Bounds[^1].AtMs < EndMs || Low != null || High != null)
            throw new InvalidDataException("包络至少含两行，须覆盖选择的时间窗并使用逐点上下界");
    }

    internal PcsFinding Evaluate(PcsSeries data, CancellationToken token)
    {
        var c = data.Condition;
        string prefix = $"{c.Id} · {Name}";
        string method = $"自定义 {Channel} {Label} [{StartMs:G7}, {EndMs:G7}) ms · {Range}";
        try
        {
            var span = data.Window(Channel, StartMs, EndMs);
            double? value = Statistic switch
            {
                PcsStatistic.Above => data.First(Channel, StartMs, EndMs, x => x >= Reference) - StartMs,
                PcsStatistic.Below => data.First(Channel, StartMs, EndMs, x => x <= Reference) - StartMs,
                PcsStatistic.Stable => data.Stable(Channel, StartMs, EndMs, Reference, Tolerance) - StartMs,
                PcsStatistic.Hold => Longest(span, Reference, Tolerance) * c.PeriodMs,
                PcsStatistic.TargetError or PcsStatistic.Envelope => Worst(data, span, token),
                PcsStatistic.MovingMean or PcsStatistic.MovingRms =>
                    Rolling(span, (int)Math.Round(Reference / c.PeriodMs), Statistic == PcsStatistic.MovingRms),
                _ => StatisticValue(Statistic, span, c.PeriodMs)
            };
            if (value == null || !double.IsFinite(value.Value))
                return new(prefix, method, TestVerdict.Indeterminate, Text: "未达到或计算无效");
            bool envelope = Statistic == PcsStatistic.Envelope;
            bool ok = envelope ? value == 0 : !(value < Low || value > High);
            var verdict = !envelope && Low == null && High == null ? TestVerdict.NotEvaluated : ok ? TestVerdict.Pass : TestVerdict.Fail;
            return new(prefix, method, verdict, value, Unit);
        }
        catch (InvalidDataException ex) { return new(prefix, method, TestVerdict.Indeterminate, Text: ex.Message); }
    }

    internal static double StatisticValue(PcsStatistic kind, ReadOnlySpan<double> values, double periodMs)
    {
        if (values.Length == 0) throw new InvalidDataException("无可用样点");
        if (kind == PcsStatistic.Percentile95)
        {
            var ordered = values.ToArray();
            Array.Sort(ordered);
            return ordered[(int)Math.Ceiling(.95 * ordered.Length) - 1];
        }
        if (kind == PcsStatistic.Slope)
            return values.Length > 1 ? (values[^1]-values[0]) * 1000 / ((values.Length-1) * periodMs)
                : throw new InvalidDataException("变化率至少需要两个样点");
        if (kind == PcsStatistic.Mean) return PcsSeries.Mean(values);
        if (kind == PcsStatistic.Integral) return PcsSeries.Mean(values) * values.Length * periodMs / 1000;
        double min = values[0], max = min, squares = 0;
        double mean = kind == PcsStatistic.StdDev ? PcsSeries.Mean(values) : 0;
        foreach (double x in values)
        {
            min = Math.Min(min, x);
            max = Math.Max(max, x);
            squares += (x-mean) * (x-mean);
        }
        return kind switch
        {
            PcsStatistic.Min => min, PcsStatistic.Max => max, PcsStatistic.AbsMax => Math.Max(Math.Abs(min), Math.Abs(max)),
            PcsStatistic.Span => max-min, PcsStatistic.Rms or PcsStatistic.StdDev => Math.Sqrt(squares / values.Length),
            _ => throw new InvalidDataException("此统计量需要完整时间轴")
        };
    }

    private static int Longest(ReadOnlySpan<double> values, double reference, double tolerance)
    {
        int run = 0, longest = 0;
        foreach (double v in values)
        {
            run = Math.Abs(v-reference) <= tolerance ? run+1 : 0;
            longest = Math.Max(longest, run);
        }
        return longest;
    }

    internal static double Rolling(ReadOnlySpan<double> values, int size, bool rms)
    {
        if (size < 1 || size > values.Length) throw new InvalidDataException("滑动窗口超出可用记录");
        double sum = 0, peak = double.NegativeInfinity;
        for (int i = 0; i < values.Length; i++)
        {
            double x = values[i];
            sum += rms ? x*x : x;
            if (i >= size)
            {
                double prior = values[i-size];
                sum -= rms ? prior*prior : prior;
            }
            if (i >= size-1) peak = Math.Max(peak, sum / size);
        }
        return rms ? Math.Sqrt(peak) : peak;
    }

    private double Worst(PcsSeries data, ReadOnlySpan<double> values, CancellationToken token)
    {
        int first = data.Index(StartMs), right = 1;
        double worst = 0;
        for (int i = 0; i < values.Length; i++)
        {
            if (i % 4096 == 0) token.ThrowIfCancellationRequested();
            double at = (first+i) * data.Condition.PeriodMs;
            if (Statistic == PcsStatistic.TargetError)
                worst = Math.Max(worst, Math.Abs(values[i] - data.Condition.Setpoint(at)));
            else
            {
                while (right < Bounds.Length-1 && Bounds[right].AtMs < at) right++;
                var a = Bounds[right-1];
                var b = Bounds[right];
                double t = (at-a.AtMs) / (b.AtMs-a.AtMs);
                worst = Math.Max(worst, Math.Max(double.Lerp(a.Low,b.Low,t) - values[i], values[i] - double.Lerp(a.High,b.High,t)));
            }
        }
        return worst;
    }
}
