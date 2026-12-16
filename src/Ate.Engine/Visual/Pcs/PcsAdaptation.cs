using SimpleSharp.TestEngine;

namespace Ate.Visual;

public sealed partial record PcsPlan
{
    private IEnumerable<PcsCase> AdaptationCases(int n)
    {
        foreach (int direction in new[] { 1,-1 })
        {
            string mode = direction > 0 ? "放电" : "充电";
            double power = direction * Regulation.HighPercent;
            PcsCase Step(string label, double initial, double target, int minutes) =>
                new("", n, mode + " " + label, 0, power, (minutes+2) * 60000, 20,
                    [new(60000, target), new((minutes+1)*60000, initial)])
                    { Initial = initial, TargetChannel = n == 30 ? "Vac" : "F" };
            if (n == 30)
            {
                int[] points = Category switch
                {
                    "A1" or "A2" => [91,95,99,101,105,109],
                    "B3" => [0,25,49,51,68,84,86,92,99,101,105,109,111,115,119,121,125],
                    _ => [86,92,99,101,105,109]
                };
                foreach (int percent in points)
                    yield return Step($"{percent}% Un", RatedV, percent * RatedV / 100,
                        percent is < 50 or > 120 ? 2 : percent is < 85 or > 110 ? 5 : 10);
            }
            else if (n == 31)
            {
                foreach (double f in new[] { 46.45,46.55,47.5,48.45,48.55,49.5,50.45,50.55,51,51.45,51.55 })
                    yield return Step(FormattableString.Invariant($"{f:G} Hz"), 50, f, f is >= 48.5 and <= 50.5 ? 10 : 1);
            }
            else
            {
                foreach (double rate in new[] { 1.95, 2.05 })
                {
                    double ramp = 1900 / rate;
                    yield return new("", n, FormattableString.Invariant($"{mode} {rate:G} Hz/s"), 0, power, 182000, 20,
                        [new(60000, 48.55, ramp), new(120000+ramp, 50.45, ramp)]) { Initial = 50.45, TargetChannel = "F" };
                }
            }
        }
    }

    private (bool Stop, int Direction) RequiredMode(PcsCase c)
    {
        double value = c.Events[0].Target;
        if (c.Item == 31) return (false, value < 48.5 ? 1 : value > 50.5 ? -1 : Math.Sign(c.Level));
        if (c.Item == 30 && Category == "B3")
        {
            double u = value / RatedV;
            return (u is < .5 or > 1.2, u < .85 ? 1 : u > 1.1 ? -1 : Math.Sign(c.Level));
        }
        return (false, Math.Sign(c.Level));
    }

    private Dictionary<string,double[]> AdaptationSignals(PcsCase c)
    {
        var required = RequiredMode(c);
        double delay = c.Item == 30 && !required.Stop ? 0 : 100;
        bool Changed(double t) => c.Item != 32 && t >= c.Events[0].AtMs + delay && t < c.Events[1].AtMs;
        double p = c.Level / 100 * RatedKW;
        return new()
        {
            [c.TargetChannel] = Samples(c, c.Setpoint),
            ["Pac"] = Samples(c, t => !Changed(t) ? p : required.Stop ? 0 : required.Direction * Math.Abs(p)),
            ["Qac"] = new double[c.Count],
            ["Run"] = Samples(c, t => Changed(t) && required.Stop ? 0 : 1),
            ["Alarm"] = Samples(c, t => Changed(t) && (required.Stop || required.Direction != Math.Sign(p)) ? 1 : 0)
        };
    }

    internal void AnalyzeAdaptation(List<PcsFinding> rows, PcsSeries data)
    {
        var c = data.Condition;
        var signal = data.Channel(c.TargetChannel);
        var p = data.Channel("Pac");
        var run = data.Flag("Run");
        var alarm = data.Flag("Alarm");
        int start = data.Index(c.Events[0].AtMs), end = data.Index(c.Events[1].AtMs);
        double expected = c.Level * RatedKW / 100;
        if (Math.Abs(PcsSeries.Mean(data.Window("Pac", 0, 60000)) - expected) > RatedKW*.01 ||
            Array.IndexOf(run, 0d, 0, start) >= 0)
            throw new InvalidDataException("阶跃前须有 1 min 正常运行记录");
        double tolerance = c.Item == 30 ? RatedV*.005 : .01;
        if (Enumerable.Range(0, c.Count).Any(i => Math.Abs(signal[i]-c.Setpoint(i*c.PeriodMs)) > tolerance))
            throw new InvalidDataException("实测与预设激励不一致，请复核时刻和幅值");
        rows.Add(new(c.Id+" 报警", "状态记录", Text: alarm.Contains(1d) ? "有报警" : "无报警"));
        rows.Add(Metric(c.Id+" 无功均值", "变化段", PcsSeries.Mean(data.Window("Qac", start*20, end*20)), "kvar"));
        if (c.Item == 32)
        {
            double rate = 0;
            for (int i = 25; i < signal.Length; i++)
                rate = Math.Max(rate, Math.Abs(signal[i]-signal[i-25]) * 2);
            bool ok = !run.Contains(0d);
            rows.Add(Metric(c.Id+" 最大频率变化率", "500 ms 滑窗", rate, "Hz/s"));
            rows.Add(new(c.Id+" 连续运行", rate <= 2 ? "8.1.9.3" : "超过 2 Hz/s 仅记录",
                rate > 2 ? TestVerdict.NotEvaluated : ok ? TestVerdict.Pass : TestVerdict.Fail, Text: ok ? "连续运行" : "发生脱网"));
            return;
        }

        var required = RequiredMode(c);
        bool InMode(int i) => required.Stop ? run[i] == 0 : run[i] == 1 && required.Direction * p[i] > 0;
        int first = start;
        while (first < end && !InMode(first)) first++;
        bool changed = required.Stop || required.Direction != Math.Sign(c.Level);
        double target = c.Events[0].Target;
        bool gridDecision = c.Item == 31 && target is < 46.5 or > 51.5;
        bool limited = c.Item == 30 && Category == "B3" && !required.Stop && target / RatedV is < .85 or > 1.1;
        if (gridDecision || limited)
        {
            int forbidden = Enumerable.Range(start, end-start).Count(i => run[i] == 1 && required.Direction * p[i] < 0);
            if (forbidden > 0) rows.Add(Pending(c.Id, $"检测到受限方向运行 {forbidden*20} ms，请复核状态切换"));
            if (gridDecision) rows.Add(External(c.Id, "需核对调度要求和设备允许的频率边界"));
            else
            {
                int stop = Array.IndexOf(run, 0d, start, end-start);
                double held = (stop >= 0 ? stop-start : end-start) * 20;
                rows.Add(Limit(c.Id+" 保持运行", "表 3 ≥ 2 s", held, "ms", held >= 2000));
            }
            return;
        }
        if (changed)
        {
            int detached = Array.IndexOf(run, 0d, start, end-start);
            if (c.Item == 31 && detached >= 0 && detached < first && (detached-start)*20 <= 200)
            {
                rows.Add(External(c.Id, "200 ms 内脱网，核对无法反向运行等特殊情形"));
                return;
            }
            rows.Add(Timed(c.Id+(required.Stop ? " 停机" : " 反向"), first == end ? null : (first-start)*20, 200));
        }
        int from = changed ? first : start;
        bool continuous = from < end && Enumerable.Range(from, end-from).All(InMode);
        rows.Add(new(c.Id+" 运行状态", c.Item == 30 ? "8.1.9.1" : "8.1.9.2", continuous ? TestVerdict.Pass : TestVerdict.Fail,
            Text: !continuous ? "状态不符" : required.Stop ? "停机" : required.Direction > 0 ? "放电" : "充电"));
    }
}
