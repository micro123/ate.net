using SimpleSharp.TestEngine;

namespace Ate.Visual;

public sealed partial record PcsPlan
{
    public double InductiveKvar { get; init; }
    public double CapacitiveKvar { get; init; }

    // Figure 9 is flat inside the deadband, linear until the 30% cap.
    internal double VoltageQ(double volts)
    {
        double u = volts / RatedV;
        return RatedKW * Math.Clamp((Math.Clamp(u, .98, 1.02) - u) * 5, -.3, .3);
    }

    internal double PowerFactorQ(double pf)
    {
        if (!double.IsFinite(pf) || pf == 0 || Math.Abs(pf) > 1) throw new InvalidDataException("功率因数超出计算范围");
        return Math.CopySign(.5 * RatedKW * Math.Sqrt(1 / (pf * pf) - 1), pf);
    }

    private IEnumerable<PcsCase> ReactiveCases()
    {
        foreach (int sign in new[] { 1, -1 })
        {
            string dir = sign > 0 ? "放电" : "充电";
            PcsCase Sequence(string mode, string channel, double initial, double[] targets, int offset = 1) =>
                new("", 14, dir + mode, 0, sign * 50, (offset + targets.Length * 2) * 60000, 20,
                    targets.Select((v, i) => new PcsEvent((offset + i * 2) * 60000, v)).ToArray())
                    { TargetChannel = channel, Initial = initial };
            yield return Sequence("电压控制", "Vac", RatedV,
                new[] { .91, 1, .95, 1, 1.05, 1, 1.09, 1 }.Select(x => x * RatedV).ToArray());
            yield return Sequence("功率因数", "PF", 1, [-.98, -.95, -.90, 1, .98, .95, .90, 1], 2);
            double fallback = QBoundary(.5 * RatedKW);
            yield return Sequence("恒无功", "Qac", 0,
                [-(CapacitiveKvar > 0 ? CapacitiveKvar : fallback), InductiveKvar > 0 ? InductiveKvar : fallback, 0]);
            yield return Sequence("在线切换", "Qac", 0, [VoltageQ(.91 * RatedV), 0, PowerFactorQ(.95), .20 * RatedKW]);
        }
    }

    private PcsCase ReactiveTarget(PcsCase c) => c with
    {
        Initial = 0, TargetChannel = "Qac",
        Events = c.Events.Select(e => e with { Target = c.TargetChannel switch
        {
            "Vac" => VoltageQ(e.Target), "PF" => PowerFactorQ(e.Target), _ => e.Target
        }}).ToArray()
    };

    private Dictionary<string,double[]> ReactiveSignals(PcsCase c)
    {
        var target = ReactiveTarget(c);
        double[] q = Response(target, 80);
        double p = c.Level * RatedKW / 100;
        bool online = c.Mode.EndsWith("在线切换");
        return new()
        {
            ["Qac"] = q, ["Pac"] = Samples(c, _ => p),
            ["Vac"] = Samples(c, t => c.TargetChannel == "Vac" ? c.Setpoint(t)
                : online && t >= 60000 && t < 180000 ? .91 * RatedV : RatedV),
            ["PF"] = q.Select(value => Math.CopySign(Math.Abs(p) / double.Hypot(p, value), value)).ToArray()
        };
    }

    internal void AnalyzeReactive(List<PcsFinding> rows, PcsSeries data)
    {
        var c = data.Condition;
        bool online = c.Mode.EndsWith("在线切换"), advisory = Category is "B2" or "B3";
        if (c.Mode.EndsWith("恒无功") && (InductiveKvar == 0 || CapacitiveKvar == 0) && c.Capture!.Source != "仿真")
            rows.Add(Pending(c.Id, "需提供 50% Pn 工况的最大感性和容性无功功率"));
        var events = ReactiveTarget(c).Events;
        for (int i = 0; i < events.Length; i++)
        {
            var e = events[i];
            double at = e.AtMs, end = at + 120000;
            string name = $"{c.Id} · {i+1}  {e.Target:G5} kvar ";
            double p = PcsSeries.Mean(data.Window("Pac", end-60000, end));
            double volts = PcsSeries.Mean(data.Window("Vac", end-60000, end));
            double pf = PcsSeries.Mean(data.Window("PF", end-60000, end));
            if (Math.Abs(p - c.Level * RatedKW/100) > RatedKW * .01)
                rows.Add(Pending(name, "有功功率未保持在 50% Pn 附近"));
            if (c.TargetChannel == "Vac" || online && i < 2)
            {
                double reference = online ? (i == 0 ? .91 * RatedV : RatedV) : c.Events[i].Target;
                rows.Add(Metric(name + "电压", $"参考 {reference:G6} V", volts, "V"));
                if (Math.Abs(volts-reference) > RatedV * .01) rows.Add(Pending(name, "核对电压设定"));
            }
            if (c.TargetChannel == "PF" || online && i == 2)
            {
                double reference = online ? .95 : c.Events[i].Target;
                rows.Add(Metric(name + "功率因数", $"参考 {reference:G5}", pf, "1"));
                if (Math.Abs(pf-reference) > .01) rows.Add(Pending(name, "核对功率因数设定和符号"));
            }
            var step = data.Step("Qac", at, end, e.Target, RatedKW, 60000);
            double deviation = Math.Abs(e.Target) >= .2 * RatedKW ? 1 : 3;
            if (online)
            {
                rows.Add(Metric(name + "实测值", "切换后末 60 s", step.Mean, "kvar"));
                rows.Add(Timed(name + "切换偏差", step.ErrorPercent, deviation, advisory, "%"));
            }
            else if (c.TargetChannel == "PF")
                rows.Add(Timed(name + "偏差", step.ErrorPercent, deviation, advisory, "%"));
            else ResponseRows(rows, name, step, advisory, deviation, "kvar", "末 60 s");
        }
        if (advisory) rows.Add(External(c.Id, "8.1.1.5 d) 推荐参数，需复核产品要求"));
        if (online && c.Capture!.Source != "仿真")
            rows.Add(External(c.Id, "核对控制模式在线切换操作及状态记录"));
    }
}
