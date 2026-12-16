using SimpleSharp.TestEngine;

namespace Ate.Visual;

public sealed partial record PcsPlan
{
    internal void AnalyzeRide(List<PcsFinding> rows, PcsCase[] expected, CancellationToken token)
    {
        var ready = new List<PcsCase>();
        foreach (var target in expected)
        {
            try
            {
                if (Record(rows, target, token) is not { } data) continue;
                var c = data.Condition;
                if (c.Level != 0 && !ready.Any(pre => pre.Ride!.Fault == c.Ride!.Fault && pre.Events.SequenceEqual(c.Events)
                    && pre.Capture!.Source == c.Capture!.Source))
                    throw new InvalidDataException("同来源空载曲线尚未通过容差检查");
                foreach (string key in RequiredChannels(c)) data.Channel(key);
                CheckRideProfile(data);
                if (c.Level == 0)
                {
                    ready.Add(c);
                    rows.Add(new(c.Id + " " + c.Mode, "空载 · 图 17 / 19", Text: "容差内"));
                    continue;
                }
                if (data.Flag("Run").Contains(0d))
                    rows.Add(new(c.Id + " 运行状态", "8.1.8.1", TestVerdict.Fail, Text: "记录中断开"));
                else rows.Add(new(c.Id + " " + c.Mode, c.Capture!.Source + " · 运行状态", TestVerdict.Pass, Text: "连续运行"));
                for (int i = 0; i < c.Events.Length-1; i++)
                    if (c.Events[i].Target != RatedV) AnalyzeDip(rows, data, i);
                RecoveryRate(rows, data);
            }
            catch (InvalidDataException ex) { rows.Add(Pending(target.Id, ex.Message)); }
        }
        if (Cases.Any(c => c.Item == expected[0].Item && c.Capture != null && c.Capture.Source != "仿真"))
            rows.Add(External("穿越条件", "待核对 20 ms 滑窗、采样率、序分量及限流能力证据"));
    }

    private void CheckRideProfile(PcsSeries data)
    {
        var c = data.Condition;
        double previous = 1;
        void Check(double from, double end, double target, double tolerance)
        {
            foreach (double v in data.Window("Vac", from, end))
                if (v < 0 || Math.Abs(v/RatedV-target) > tolerance+1e-9)
                    throw new InvalidDataException($"电压曲线超出容差，核对 {from:G}–{end:G} ms");
        }
        Check(0, c.Events[0].AtMs, 1, .05);
        for (int i = 0; i < c.Events.Length; i++)
        {
            var e = c.Events[i];
            double ratio = e.Target / RatedV;
            double end = i+1 == c.Events.Length ? c.DurationMs : c.Events[i+1].AtMs;
            double tolerance = ratio == 1 ? previous > 1 ? .05 : .10 : ratio > 1 ? .02 : .05;
            Check(e.AtMs + 20, end, ratio, tolerance);
            previous = ratio;
        }
    }

    private void AnalyzeDip(List<PcsFinding> rows, PcsSeries data, int index)
    {
        var c = data.Condition;
        var trigger = c.Events[index];
        bool high = trigger.Target > RatedV;
        double begin = trigger.AtMs, end = c.Events[index+1].AtMs;
        string title = $"{c.Id} · {index+1}";
        bool Abnormal(double x) => high ? x > 1.1 * RatedV : x < LowBoundary * RatedV;
        double at = data.First("Vac", begin, begin+21, Abnormal) ??
            throw new InvalidDataException("未达到异常电压阈值");
        double until = data.First("Vac", end, end+21, v => !Abnormal(v)) ??
            throw new InvalidDataException("未检测到电压离开故障区间");
        rows.Add(Metric(title + " 持续", $"实测边沿 · 目标 {end-begin:G} ms", until-at, "ms"));
        if (!Support) return;
        bool asym = c.Item == 27 && c.Ride!.Fault != "三相";
        double u = PcsSeries.Mean(data.Window(asym ? "Vpos" : "Vac", begin+20, end)) / RatedV;
        double k = c.Ride!.Gain;
        if (asym && (u < .6 || u > LowBoundary))
        {
            rows.Add(External(title, "正序电压超出式 (6)/(7) 区间，需核对不平衡度抑制"));
            return;
        }
        double after = index+2 < c.Events.Length ? c.Events[index+2].AtMs : c.DurationMs;
        void Increment(string key, double target)
        {
            double zero = PcsSeries.Mean(data.Window(key, 2900, 3000));
            double mean = PcsSeries.Mean(data.Window(key, at+60, until)) - zero;
            if (Math.Abs(target) < 1e-9)
            {
                rows.Add(Metric(title + " " + key, "零增量", mean, "A"));
                return;
            }
            double? response = data.First(key, at, until, x => (x-zero)/target >= .9) - at;
            double? steady = data.Stable(key, at, until, zero + target, RatedA * .1) - at;
            double? exit = data.First(key, until, after, x => (x-zero)/target <= .1) - until;
            bool ok = response <= 30 && steady <= 60 && exit <= 30 && Math.Abs(mean-target) <= .1 * RatedA;
            string T(double? t) => t.HasValue ? $"{t:G}" : "—";
            var verdict = asym ? TestVerdict.NotEvaluated : ok ? TestVerdict.Pass : TestVerdict.Fail;
            rows.Add(new(title + " Δ" + key, $"目标 {target:G6} A · 响应 / 调节 / 退出 ms", verdict,
                Text: $"{mean:G6} A · {T(response)} / {T(steady)} / {T(exit)}"));
            if (asym && !ok) rows.Add(Pending(title, "不对称故障动态无功响应需复核"));
        }
        Increment("Iq", DeltaIq(u, k));
        if (asym)
        {
            double neg = PcsSeries.Mean(data.Window("Vneg", begin+20, end)) / RatedV;
            if (neg < 0) throw new InvalidDataException("负序电压有效值不能为负");
            Increment("Ineg", neg * k * RatedA);
        }
    }

    private void RecoveryRate(List<PcsFinding> rows, PcsSeries data)
    {
        var c = data.Condition;
        double end = c.Events[^1].AtMs;
        double prior = PcsSeries.Mean(data.Window("Pac", 2000, 3000));
        if (Math.Abs(prior - c.Level * RatedKW / 100) > RatedKW * .01)
            throw new InvalidDataException("故障前功率与设定不一致");
        double change = Math.Abs(prior - data.Channel("Pac")[data.Index(end)-1]);
        double? dt = data.Stable("Pac", end, c.DurationMs, prior, RatedKW * .01) - end;
        if (dt == null) rows.Add(new(c.Id + " 有功恢复", "8.1.8.3", TestVerdict.Fail, Text: "未恢复"));
        else if (dt == 0) rows.Add(new(c.Id + " 有功恢复", "±1% Pn 预筛 · 1 ms 步长", Text: "保持或首点恢复"));
        else if (change == 0) rows.Add(Pending(c.Id, "清除后有功再次偏离，复核恢复速率"));
        else
        {
            double speed = change / RatedKW * 100000 / dt.Value;
            rows.Add(Limit(c.Id + " 有功恢复速率", "8.1.8.3 ≥ 30% Pn/s", speed, "% Pn/s", speed >= 30));
        }
    }
}
