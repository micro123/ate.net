using SimpleSharp.TestEngine;

namespace Ate.Visual;

public sealed partial record PcsPlan
{
    private IEnumerable<PcsCase> QualityCases(int item)
    {
        if (item == 22)
        {
            yield return new("", item, "并网放电", 0, 100, 600000, 200, []);
            yield break;
        }
        if (item == 26)
        {
            yield return new("", item, "离网阻性负载", 0, 20, 241000, 20,
                [new(1000, RatedKW), new(121000, .2 * RatedKW)]) { Initial = .2 * RatedKW };
            yield break;
        }
        double period = item switch { 20 or 57 => 1, 24 => 3000, _ => 600000 };
        if (Mode != "离网型" || item is 20 or 57)
            foreach (string mode in new[] { "并网放电", "并网充电" })
                foreach (int level in new[] { 33,66,100 })
                    yield return new("", item, mode, 0, level, 600000, period, [])
                        { Lines = item switch { 20 => 50, 57 => 16, _ => 0 } };
        if (Mode != "并网型" && item is 21 or 23 or 24)
            foreach (int level in new[] { 0,100 })
                yield return new("", item, "离网", 0, level, 600000, period, []);
    }

    private Dictionary<string,double[]> QualitySignals(PcsCase c)
    {
        if (c.Item == 20)
        {
            if (c.Count < 50) throw new InvalidDataException("谐波演示至少需要 50 行");
            var order = Enumerable.Range(1, c.Count).Select(k => k == 1 ? 0d : k).ToArray();
            var current = order.Select(n => n == 0 ? 0 : .006 * RatedA / n).ToArray();
            current[0] = Math.Sqrt(current.Sum(x => x*x));
            return new() { ["Order"] = order, ["Iharm"] = current };
        }
        return c.Item switch
        {
            21 => new() { ["THD"] = Samples(c, _ => 1.2) },
            22 => new() { ["Ioffset"] = Samples(c, _ => .002 * RatedA) },
            23 => new() { ["Udev"] = Samples(c, _ => -1.1), ["Phase"] = Samples(c, _ => 1.5) },
            24 => new() { ["Unbalance"] = Samples(c, t => t == 0 ? 2.5 : .8) },
            26 => new() { ["Vac"] = Samples(c, t => RatedV * (t is >= 1000 and < 1080 ? .82 :
                t is >= 121000 and < 121080 ? 1.16 : 1.02)) },
            57 => new() { ["F"] = Samples(c, t => 25 + 50 * t), ["InterV"] = Samples(c, _ => RatedV * .0005),
                ["FundV"] = Samples(c, _ => RatedV) },
            _ => throw new InvalidDataException("未知电能质量项目")
        };
    }

    internal static double HarmonicLimit(int n) => n % 2 == 0
        ? n switch { <= 10 => 1, <= 16 => .5, <= 22 => .375, <= 34 => .15, _ => .075 }
        : n switch { <= 9 => 4, <= 15 => 2, <= 21 => 1.5, <= 33 => .6, <= 49 => .3, _ => double.NaN };

    private void AnalyzeHarmonics(List<PcsFinding> rows, PcsSeries data)
    {
        var c = data.Condition;
        var orders = data.Channel("Order");
        var observed = new HashSet<int>();
        double total = -1, highest = 0;
        for (int i = 0; i < c.Count; i++)
        {
            double order = orders[i], current = data.Channel("Iharm")[i];
            if (order is < 0 or 1 or > 10000 || order != Math.Floor(order) || !observed.Add((int)order) || current < 0)
                throw new InvalidDataException("谐波次数无效、重复或有效值为负");
            if (order == 0) { total = current; continue; }
            highest = Math.Max(highest, current);
            double max = HarmonicLimit((int)order), v = current / RatedA * 100;
            string name = $"{c.Id} · {order} 次";
            if (double.IsNaN(max)) rows.Add(Metric(name, "另核高次要求", v, "% In"));
            else rows.Add(Limit(name, $"表 1 ≤ {max:G}%", v, "% In", v <= max));
        }
        if (total < highest || Enumerable.Range(2, 49).Any(n => !observed.Contains(n)))
            throw new InvalidDataException("需提供总量与 2 至 50 次记录，且总量不小于各次值");
        rows.Add(Limit(c.Id + " 总谐波电流", "8.1.7.1 ≤ 5%", total / RatedA * 100, "% In", total <= .05 * RatedA));
        if (c.Capture!.Source != "仿真") rows.Add(External(c.Id, "核对 GB/T 14549 方法、测量带宽及电网背景剔除"));
    }

    private void AnalyzeInterharmonics(List<PcsFinding> rows, PcsSeries data)
    {
        var seen = new HashSet<double>();
        var c = data.Condition;
        for (int i = 0; i < c.Count; i++)
        {
            double f = data.Channel("F")[i], u = data.Channel("InterV")[i], fund = data.Channel("FundV")[i];
            if (f <= 0 || f % 50 == 0 || !seen.Add(f) || u < 0 || fund <= 0)
                throw new InvalidDataException("核对非整数倍频点、间谐波和基波电压");
            double rate = u / fund * 100;
            double bound = RatedV <= 1000 ? f < 100 ? .2 : .5 : f < 100 ? .16 : .4;
            string rule = f > 800 ? "超出表 1 频带" : $"PCC 参考 {bound:G}% · " + (rate > bound ? "偏离" : "以内");
            rows.Add(Metric($"{c.Id} · {f:G7} Hz", rule, rate, "%"));
        }
        rows.Add(External(c.Id, "核对 GB/T 24337 测点、单用户分配与测量方法"));
    }

    internal void AnalyzeQuality(List<PcsFinding> rows, PcsSeries data)
    {
        var c = data.Condition;
        string id = c.Id + " ";
        bool island = c.Mode == "离网";
        double Max(string key) => PcsRule.StatisticValue(PcsStatistic.AbsMax, data.Channel(key), c.PeriodMs);
        switch (c.Item)
        {
            case 20: AnalyzeHarmonics(rows, data); break;
            case 21:
                double thd = Max("THD");
                if (data.Channel("THD").Min() < 0) throw new InvalidDataException("畸变率须非负");
                if (island) rows.Add(Limit(id+"总谐波畸变率", "8.1.7.2.2 ≤ 3%", thd, "%", thd <= 3));
                else
                {
                    double? bound = RatedV switch { 380 => 5, 6000 or 10000 => 4, 35000 => 3, _ => null };
                    rows.Add(Metric(id+"总谐波畸变率", bound.HasValue ? $"PCC 参考 {bound}% · " + (thd > bound ? "偏离" : "以内")
                        : "核对接入电压等级", thd, "%"));
                    rows.Add(External(id, "按 GB/T 14549 核对测点和各次含量"));
                }
                break;
            case 22:
                if (data.Channel("Ioffset").Min() < 0) throw new InvalidDataException("直流分量有效值不能为负");
                double offset = PcsSeries.Mean(data.Window("Ioffset"));
                rows.Add(Metric(id+"直流分量", "10 min 均值", offset, "A"));
                rows.Add(Limit(id+"占额定电流", "8.1.7.3 ≤ 0.5%", offset / RatedA * 100, "%", offset <= .005 * RatedA));
                break;
            case 23:
                double deviation = Max("Udev");
                if (island)
                {
                    double phase = Max("Phase");
                    rows.Add(Limit(id+"电压偏差绝对值", "8.1.7.4.2 ≤ 5%", deviation, "%", deviation <= 5));
                    rows.Add(Limit(id+"相位偏差绝对值", "8.1.7.4.2 < 3°", phase, "°", phase < 3));
                }
                else
                {
                    rows.Add(Metric(id+"电压偏差绝对值", "GB/T 12325", deviation, "%"));
                    rows.Add(External(id, "按供电电压等级、接线和测量依据复核"));
                }
                break;
            case 24:
                double p95 = PcsRule.StatisticValue(PcsStatistic.Percentile95, data.Channel("Unbalance"), c.PeriodMs);
                double peak = Max("Unbalance");
                if (data.Channel("Unbalance").Min() < 0) throw new InvalidDataException("不平衡度不能为负");
                rows.Add(island ? Limit(id+"不平衡度 P95", "8.1.7.5.2 < 2%", p95, "%", p95 < 2)
                    : Metric(id+"不平衡度 P95", "3 s · 最近秩", p95, "%"));
                rows.Add(island ? Limit(id+"最大不平衡度", "短时 ≤ 4%", peak, "%", peak <= 4)
                    : Metric(id+"最大不平衡度", "3 s · 200 点", peak, "%"));
                if (!island) rows.Add(External(id, "按 GB/T 15543 核对并网统计周期和接入点"));
                break;
            case 26:
                double Worst(double start, double end)
                {
                    var v = data.Window("Vac", start, end);
                    double worst = 0;
                    foreach (double x in v) worst = Math.Max(worst, Math.Abs(x-RatedV) / RatedV * 100);
                    return worst;
                }
                double transient = 0, steady = 0;
                foreach (var e in c.Events)
                {
                    double spike = Worst(e.AtMs, e.AtMs + 100), after = Worst(e.AtMs+100, e.AtMs+120000);
                    string step = e.Target == RatedKW ? "突增" : "突减";
                    rows.Add(Metric(id+step+"瞬变", "前 100 ms", spike, "%"));
                    rows.Add(Metric(id+step+"稳态偏差", "100 ms 起", after, "%"));
                    transient = Math.Max(transient, spike);
                    steady = Math.Max(steady, after);
                }
                rows.Add(Limit(id+"最大瞬变", "8.1.7.7 ≤ 30%", transient, "%", transient <= 30));
                rows.Add(Limit(id+"最大稳态偏差", "8.1.7.7 ≤ 10%", steady, "%", steady <= 10));
                break;
            case 57: AnalyzeInterharmonics(rows, data); break;
        }
    }
}
