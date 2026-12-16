using SimpleSharp.TestEngine;

namespace Ate.Visual;

internal readonly record struct PcsResponse(double Start, double? ResponseMs, double? SettledMs, double Mean, double ErrorPercent);

internal sealed partial class PcsSeries
{
    public double? First(string key, double start, double end, Func<double,bool> predicate)
    {
        var values = Window(key, start, end);
        for (int i = 0; i < values.Length; i++)
            if (predicate(values[i])) return (i + Index(start)) * Condition.PeriodMs;
        return null;
    }

    public double? Stable(string key, double start, double end, double target, double tolerance)
    {
        var values = Window(key, start, end);
        int index = values.Length;
        while (index > 0 && Math.Abs(values[index-1] - target) <= tolerance) index--;
        return index < values.Length ? (Index(start) + index) * Condition.PeriodMs : null;
    }

    public PcsResponse Step(string key, double at, double end, double target, double rating, double averageMs)
    {
        int first = Index(at);
        if (first == 0 || rating <= 0 || averageMs <= 0 || averageMs > end - at)
            throw new InvalidDataException("阶跃需要指令前实测值及完整均值窗口");
        double from = Channel(key)[first-1], change = target - from;
        if (change == 0) throw new InvalidDataException("目标等于初值，无法计算响应时间");
        double? t1 = First(key, at, end, x => (x - from) / change >= .9);
        double? t2 = Stable(key, at, end, target, rating * .01);
        double mean = Mean(Window(key, end - averageMs, end));
        return new(from, t1 - at, t2 - at, mean, Math.Abs(target - mean) / rating * 100);
    }
}

public sealed partial record PcsPlan
{
    private IEnumerable<PcsCase> ActiveCases(int n)
    {
        foreach (int direction in new[] { 1, -1 })
        {
            string mode = direction > 0 ? "放电" : "充电";
            double pn = direction * RatedKW;
            if (n == 3)
                yield return new("", n, mode, 0, 100, 130000, 200, [new(0, pn), new(125000, 0)]);
            else
                yield return new("", n, mode, 0, 100, 660000, 20, [new(60000, .8 * pn), new(180000, .6 * pn),
                    new(300000, .4 * pn), new(420000, .2 * pn), new(540000, pn)]) { Initial = pn };
        }
    }

    private static double[] Response(PcsCase c, double transitionMs)
    {
        double last = c.Initial;
        int index = -1;
        return Samples(c, t =>
        {
            while (index + 1 < c.Events.Length && t >= c.Events[index+1].AtMs)
            {
                if (index >= 0) last = c.Events[index].Target;
                index++;
            }
            if (index < 0) return last;
            var e = c.Events[index];
            return double.Lerp(last, e.Target, Math.Min(1, (t-e.AtMs) / Math.Max(e.RampMs, transitionMs)));
        });
    }

    internal void AnalyzeStart(List<PcsFinding> rows, PcsSeries data)
    {
        var c = data.Condition;
        double sign = c.Mode == "放电" ? 1 : -1;
        double begin = c.Events[0].AtMs, stop = c.Events[1].AtMs;
        double? up = data.First("Pac", begin, stop, value => sign * value >= .9 * RatedKW);
        double? down = data.First("Pac", stop, c.DurationMs, value => Math.Abs(value) <= .1 * RatedKW);
        string label = c.Id + " " + c.Mode;
        if (up.HasValue) rows.Add(Metric(label + "启动", "首次达到 90% Pn", up.Value - begin, "ms"));
        else rows.Add(Pending(label + "启动", "未达到 90% Pn"));
        if (down.HasValue) rows.Add(Metric(label + "停机", "首次降至 10% Pn", down.Value - stop, "ms"));
        else rows.Add(Pending(label + "停机", "未降至 10% Pn"));
        double? rated = data.Stable("Pac", begin, stop, sign * RatedKW, .01 * RatedKW);
        if (rated == null || stop - rated < 120000)
            rows.Add(Pending(label, "请核对额定功率保持 2 min，预筛带宽 ±1% Pn"));
        else if (up != null && down != null)
            rows.Add(new(label + "启停", "7.1 功能检查 · 不设时间上限", TestVerdict.Pass, Text: "达到两阈值"));
    }

    private static PcsFinding Timed(string name, double? value, double limit, bool advisory = false, string unit = "ms")
    {
        string rule = (advisory ? "建议 " : "") + $"≤ {limit:G} {unit}";
        if (advisory) return value == null ? Pending(name, "未达到建议值") :
            Metric(name, rule + (value <= limit ? " · 满足" : " · 偏离"), value.Value, unit);
        return value == null ? new(name, rule, TestVerdict.Fail, Text: "窗口内未达到") :
            Limit(name, rule, value.Value, unit, value <= limit);
    }

    private void ResponseRows(List<PcsFinding> rows, string prefix, PcsResponse step,
        bool advisory, double? deviation, string unit, string average)
    {
        rows.Add(Metric(prefix + "实测均值", $"{average} · 初值 {step.Start:G6}", step.Mean, unit));
        rows.Add(Timed(prefix + "响应", step.ResponseMs, 100, advisory));
        rows.Add(Timed(prefix + "调节", step.SettledMs, 300, advisory));
        rows.Add(deviation.HasValue ? Timed(prefix + "偏差", step.ErrorPercent, deviation.Value, advisory, "%")
            : Metric(prefix + "偏差", "|目标 − 均值| / Pn", step.ErrorPercent, "%"));
    }

    internal void AnalyzeActive(List<PcsFinding> rows, PcsSeries data)
    {
        var c = data.Condition;
        bool advisory = Category is "B2" or "B3";
        for (int i = 0; i < c.Events.Length; i++)
        {
            var e = c.Events[i];
            var step = data.Step("Pac", e.AtMs, e.AtMs + 120000, e.Target, RatedKW, 60000);
            ResponseRows(rows, $"{c.Id} {e.Target:G5} kW ", step, advisory, 1, "kW", "末 60 s");
        }
        if (advisory) rows.Add(External(c.Id, "8.1.1.2 c) 推荐值，需复核产品要求"));
    }
}
