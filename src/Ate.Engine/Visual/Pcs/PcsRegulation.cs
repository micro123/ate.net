using SimpleSharp.TestEngine;

namespace Ate.Visual;

public sealed record PcsRegulation(double LowPercent = 20, double HighPercent = 80, double DroopPercent = 2,
    double DeadbandHz = .04, double LimitPercent = 20, double InertiaSeconds = 8, int RateWindowMs = 100)
{
    internal void Validate()
    {
        double[] fields = [LowPercent, HighPercent, DroopPercent, DeadbandHz, LimitPercent, InertiaSeconds];
        if (fields.Any(x => !double.IsFinite(x)) || LowPercent is < 10 or > 30 || HighPercent is < 70 or > 100 ||
            DroopPercent is < .5 or > 3 || DeadbandHz is < .03 or > .05 || LimitPercent is < 20 or > 100 ||
            InertiaSeconds is < 4 or > 12 || RateWindowMs is < 100 or > 200 || RateWindowMs % 20 != 0)
            throw new InvalidDataException("请检查调频、惯量参数和频率变化率窗口（20 ms 的整数倍）");
    }

    internal double Primary(double hz) => Math.Abs(hz-50) <= DeadbandHz + 1e-12 ? 0 :
        Math.Clamp(-(hz-50) / 50 / (DroopPercent / 100), -LimitPercent / 100, LimitPercent / 100);

    internal double Inertia(double hz, double rate) =>
        Math.Abs(hz-50) > DeadbandHz + 1e-12 && (hz-50) * rate > 0 ? -InertiaSeconds / 50 * rate : 0;
}

public sealed partial record PcsPlan
{
    public PcsRegulation Regulation { get; init; } = new();

    private IEnumerable<PcsCase> FrequencyCases(int n)
    {
        double[] settings = [48.6,49.8,49.9,49.95,49.98,50.02,50.05,50.10,50.20,50.40];
        var events = new List<PcsEvent>();
        foreach (double hz in settings)
        {
            double at = 5000 + events.Count * 12500;
            events.Add(new(at, hz));
            events.Add(new(at + 20000, 50));
        }
        foreach (string mode in new[] { "放电", "充电" })
            foreach (double level in new[] { Regulation.LowPercent, Regulation.HighPercent })
                yield return new("", n, mode, 0, level, n == 12 ? 255000 : 262000, 20, n == 12 ? [..events] :
                    [new(5000, 48.5, 3000), new(68000, 50, 3000), new(191000, 51.5, 3000), new(254000, 50, 3000)])
                    { TargetChannel = "F", Initial = 50 };
    }

    private double InitialP(PcsCase c) => (c.Mode == "放电" ? 1 : -1) * RatedKW * c.Level / 100;

    private Dictionary<string,double[]> FrequencySignals(PcsCase c)
    {
        double p = InitialP(c);
        var events = new List<PcsEvent>();
        foreach (var e in c.Events)
        {
            if (c.Item == 12) events.Add(new(e.AtMs, p + Regulation.Primary(e.Target) * RatedKW));
            else if (e.Target != 50)
            {
                double rate = (e.Target-50) * 1000 / e.RampMs;
                double at = e.AtMs + (Math.Floor(Regulation.DeadbandHz * 1000 / Math.Abs(rate) / c.PeriodMs + 1e-9) + 1) * c.PeriodMs;
                events.Add(new(at, p + Regulation.Inertia(e.Target, rate) * RatedKW));
                events.Add(new(e.AtMs + e.RampMs, p));
            }
        }
        return new() { ["F"] = Samples(c, c.Setpoint), ["Pac"] = Response(c with { Initial = p, Events = [..events] }, 80) };
    }

    internal void AnalyzeFrequency(List<PcsFinding> rows, PcsSeries data)
    {
        var c = data.Condition;
        var f = data.Channel("F");
        double p = InitialP(c);
        for (int i = 0; i < c.Events.Length; i += 2)
        {
            var e = c.Events[i];
            string prefix = $"{c.Id} · {e.Target:G6} Hz ";
            double at = e.AtMs, end = c.Item == 12 ? at+20000 : at+e.RampMs;
            double baseline = PcsSeries.Mean(data.Window("Pac", at-1000, at));
            if (Math.Abs(baseline-p) > .01 * RatedKW || Math.Abs(f[data.Index(at)-1]-50) > .005)
                rows.Add(Pending(prefix, "请核对基准功率及 50 Hz 初值"));
            double delta;
            if (c.Item == 12)
            {
                double measured = PcsSeries.Mean(data.Window("F", at+1000, end));
                if (Math.Abs(measured - e.Target) > .005) rows.Add(Pending(prefix, "实测频率偏离测点，核对频率记录"));
                delta = Regulation.Primary(e.Target);
            }
            else
            {
                double? trigger = data.First("F", at, end, x => Math.Abs(x - 50) > Regulation.DeadbandHz + 1e-12);
                if (trigger == null) throw new InvalidDataException("实测频率未离开惯量死区");
                int pos = data.Index(trigger.Value);
                double rate = (f[pos + Regulation.RateWindowMs / 20] - f[pos]) * 1000 / Regulation.RateWindowMs;
                rows.Add(Metric(prefix + "变化率", $"{Regulation.RateWindowMs} ms 窗", rate, "Hz/s"));
                if (Math.Abs(rate - (e.Target - 50) / 3) > .01 || Math.Abs(f[data.Index(end)] - e.Target) > .005)
                    rows.Add(Pending(prefix, "实测斜率或平台频率偏离图 8"));
                delta = Regulation.Inertia(f[pos], rate);
                at = trigger.Value;
            }
            double target = p + delta * RatedKW;
            if (delta == 0)
            {
                double error = Math.Abs(PcsSeries.Mean(data.Window("Pac", end-1000, end)) - p) / RatedKW * 100;
                rows.Add(Metric(prefix + "死区偏差", "末秒均值 · 不计算零增量时间", error, "%"));
                if (error > 1) rows.Add(Pending(prefix, "死区偏差超过 1% Pn，核对控制状态"));
                continue;
            }
            var step = data.Step("Pac", at, end, target, RatedKW, 1000);
            rows.Add(Metric(prefix + "功率目标", c.Item == 12 ? "8.1.1.3 式 (1)" : "8.1.1.4 式 (3)", target, "kW"));
            ResponseRows(rows, prefix, step, false, null, "kW", "末 1 s");
            var back = c.Events[i+1];
            double check = back.AtMs + back.RampMs + 1000;
            if (Math.Abs(f[data.Index(check)]-50) > .005 ||
                Math.Abs(PcsSeries.Mean(data.Window("Pac", check, check + 1000)) - p) > RatedKW * .01)
                rows.Add(Pending(prefix, "恢复后未回到基准频率和功率"));
        }
    }
}
