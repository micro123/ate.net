using SimpleSharp.TestEngine;

namespace Ate.Visual;

internal sealed partial class PcsSeries
{
    internal double[] Flag(string key)
    {
        var values = Channel(key);
        return Array.TrueForAll(values, x => x is 0 or 1) ? values :
            throw new InvalidDataException($"{key} 状态必须为 0 或 1");
    }

    internal double Edge(string key, double state, double start = 0)
    {
        var values = Flag(key);
        for (int i = Math.Max(1, Index(start)); i < values.Length; i++)
            if (values[i] == state && values[i-1] != state) return i * Condition.PeriodMs;
        throw new InvalidDataException($"{key} 缺少切换至 {state:G} 的边沿");
    }
}

public sealed partial record PcsPlan
{
    private IEnumerable<PcsCase> TransferCases(int item)
    {
        if (item == 15)
        {
            yield return new("", 15, "放电过载", 0, 100, 783000, 200,
                [new(0, RatedA * 1.1, 1000), new(601000, RatedA, 1000), new(722000, RatedA * 1.2, 1000)])
                { Initial = RatedA, TargetChannel = "Iac" };
        }
        else if (item == 16)
        {
            yield return new("", 16, "放电→充电→放电", 0, 100, 543000, 20,
                [new(181000, -RatedKW), new(362000, RatedKW)]) { Initial = RatedKW };
        }
        else
            foreach (string mode in new[] { "主动离网", "被动离网", "恢复并网" })
                foreach (double load in new[] { 100,66,33 })
                {
                    bool toGrid = mode == "恢复并网";
                    yield return new("", 17, mode, 0, load, 124000, 20, [new(120000, toGrid ? 1 : 0)])
                        { TargetChannel = toGrid ? "Sync" : "Grid", Initial = toGrid ? 0 : 1 };
                }
    }

    private Dictionary<string,double[]> TransferSignals(PcsCase c)
    {
        double[] vac = Samples(c, _ => RatedV);
        if (c.Item == 15) return new()
        {
            ["Vac"] = vac, ["Iac"] = Samples(c, c.Setpoint), ["Run"] = Samples(c, _ => 1),
            ["Alarm"] = new double[c.Count], ["Trip"] = new double[c.Count]
        };
        if (c.Item == 16) return new() { ["Vac"] = vac, ["Pac"] = Response(c, 80) };
        bool toGrid = c.Mode == "恢复并网";
        double start = c.Events[0].AtMs;
        double recover = start + (c.Mode == "被动离网" ? 300 : 100);
        return new()
        {
            ["Vac"] = vac, ["Vload"] = Samples(c, t => !toGrid && t >= start && t < recover ? .8 * RatedV : RatedV),
            ["Iac"] = Samples(c, t => toGrid && t >= start ? (t < recover ? 0 : RatedA) : RatedA * c.Level / 100),
            ["Sync"] = Samples(c, t => toGrid && t >= start ? 1 : 0)
        };
    }

    internal void AnalyzeOverload(List<PcsFinding> rows, PcsSeries data)
    {
        var c = data.Condition;
        if (data.Channel("Vac").Min() <= 0) throw new InvalidDataException("请核实额定电压条件");
        for (int i = 0; i < c.Events.Length; i++)
        {
            var e = c.Events[i];
            double start = e.AtMs + e.RampMs, end = i+1 < c.Events.Length ? c.Events[i+1].AtMs : c.DurationMs;
            double min = double.PositiveInfinity;
            foreach (double sample in data.Window("Iac", start, end)) min = Math.Min(min, sample);
            rows.Add(Limit($"{c.Id}  {end/1000 - start/1000:G} s 最小电流",
                $"8.1.2 ≥ {e.Target:G6} A", min, "A", min >= Math.BitDecrement(e.Target)));
        }
        bool ok = !data.Flag("Run").Contains(0d) && !data.Flag("Trip").Contains(1d);
        rows.Add(new(c.Id + " 过载运行", "9.6 运行及保护", ok ? TestVerdict.Pass : TestVerdict.Fail,
            Text: ok ? "持续运行" : "停机或保护动作"));
        if (data.Flag("Alarm").Contains(1d)) rows.Add(External(c.Id, "过载期间有报警，核对报警记录"));
    }

    internal void AnalyzeReversal(List<PcsFinding> rows, PcsSeries data)
    {
        var c = data.Condition;
        if (data.Channel("Vac").Min() <= 0) throw new InvalidDataException("交流电压记录无效");
        for (int i = 0; i < c.Events.Length; i++)
        {
            var e = c.Events[i];
            double end = i+1 < c.Events.Length ? c.Events[i+1].AtMs : c.DurationMs;
            int dir = Math.Sign(e.Target);
            string title = c.Id + (dir < 0 ? " 放电→充电" : " 充电→放电");
            bool held = data.Stable("Pac", e.AtMs-180000, e.AtMs, -e.Target, RatedKW*.01) == e.AtMs-180000 &&
                data.Stable("Pac", end-180000, end, e.Target, RatedKW*.01) == end-180000;
            if (!held) rows.Add(Pending(title, "须核对转换前后 3 min 额定运行，预筛 ±1% Pn"));
            double? from = data.First("Pac", e.AtMs, end, x => dir * x >= -.9 * RatedKW);
            double? to = data.First("Pac", from ?? e.AtMs, end, x => dir * x >= .9 * RatedKW);
            rows.Add(Timed(title + " 90% 转换", to - from, 100));
        }
    }

    internal void AnalyzeTransfer(List<PcsFinding> rows, PcsCase[] expected,CancellationToken token=default)
    {
        foreach (var group in expected.GroupBy(c => c.Mode))
        {
            bool toGrid = group.Key == "恢复并网";
            double max = group.Key == "被动离网" ? 2000 : 200;
            Group(rows, group.Key + "最大切换时间", group.ToArray(), data =>
            {
                var c = data.Condition;
                data.Channel("Vac");
                data.Channel("Vload");
                data.Channel("Iac");
                double at = toGrid ? data.Edge("Sync", 1) : c.Events[0].AtMs;
                string key = toGrid ? "Iac" : "Vload";
                double target = toGrid ? PcsSeries.Mean(data.Window("Iac", c.DurationMs - 1000)) : RatedV;
                if (toGrid && target <= 0) throw new InvalidDataException("最终电流无效");
                if (c.DurationMs - at < max + 1000) throw new InvalidDataException("切换后记录过短");
                double? settled = data.Stable(key, at, c.DurationMs, target, toGrid ? .1 * RatedA : .05 * RatedV);
                string name = $"{c.Id} {group.Key} {c.Level:G}%";
                if (settled == null)
                {
                    rows.Add(Timed(name, null, max, toGrid));
                    throw new InvalidDataException("未进入持续稳定区间");
                }
                rows.Add(Metric(name, toGrid ? "同期起 · 末秒均值 ±10% In" : "负载电压 ±5% Un", settled.Value-at, "ms"));
                return settled.Value-at;
            }, (name, ms) => Timed(name, ms, max, toGrid),token);
        }
    }
}
