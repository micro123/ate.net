using SimpleSharp.TestEngine;

namespace Ate.Visual;

public sealed record PcsLoad(int ActiveOffset, int ReactiveOffset);

public sealed partial record PcsPlan
{
    private PcsCase IslandPoint(int level, int dp, int dq) =>
        new("", 33, $"放电 P{dp:+0;-0;0} Q{dq:+0;-0;0}", 0, level, 4000, 20, [new(1000, 0)])
            { Load = new(dp,dq), TargetChannel = "Grid", Initial = 1 };

    private IEnumerable<PcsCase> IslandBase()
    {
        int[] levels = [100,66,33];
        foreach (int level in levels) yield return IslandPoint(level,0,0);
        int[] offsets = [-5,0,5];
        foreach (int p in offsets)
            foreach (int q in offsets)
                if (p != 0 || q != 0) yield return IslandPoint(100,p,q);
        foreach (int level in levels[1..])
            for (int q = -5; q <= 5; q++)
                if (q != 0) yield return IslandPoint(level,0,q);
    }

    private IEnumerable<PcsCase> IslandCases()
    {
        foreach (var c in IslandBase()) yield return c;
        var known = new Dictionary<(int Power,int P,int Q),double>();
        foreach (var c in Cases.Where(c => c.Item == 33 && c.Capture != null && c.Load != null))
        {
            try
            {
                if (c.Level is not (100 or 66 or 33) || !Matches(c, IslandPoint((int)c.Level, c.Load!.ActiveOffset, c.Load.ReactiveOffset))) continue;
                double time = IslandTime(c.Capture!.Unpack(c));
                known.TryAdd(((int)c.Level,c.Load.ActiveOffset,c.Load.ReactiveOffset), time);
            }
            catch (InvalidDataException) { /* Missing edges are reported by AnalyzeIsland. */ }
        }
        if (known.TryGetValue((100,0,0), out var balanced) &&
            known.Any(k => k.Key.Power == 100 && Math.Max(Math.Abs(k.Key.P), Math.Abs(k.Key.Q)) == 5 && k.Value > balanced))
            for (int p = -10; p <= 10; p += 5)
                for (int q = -10; q <= 10; q += 5)
                    if (Math.Max(Math.Abs(p),Math.Abs(q)) == 10) yield return IslandPoint(100,p,q);
        foreach (int level in new[] { 66, 33 })
            foreach (int dir in new[] { -1,1 })
            {
                bool rising = known.TryGetValue((level,0,0), out var last);
                for (int i = 1; i <= 5 && rising; i++)
                {
                    rising = known.TryGetValue((level,0,dir*i), out var next) && next > last;
                    last = next;
                }
                if (!rising) continue;
                for (int i = 6; i < 100; i++)
                {
                    yield return IslandPoint(level,0,dir*i);
                    if (!known.TryGetValue((level,0,dir*i), out var next) || next < last) break;
                    last = next;
                }
            }
    }

    private Dictionary<string,double[]> IslandSignals(PcsCase c)
    {
        double p = c.Level * RatedKW / 100;
        var load = c.Load!;
        bool rated = c.Level == 100;
        int q = Math.Abs(load.ReactiveOffset);
        int wait = rated ? (q == 5 ? 400 : 300) : 200 + (q >= 6 ? 0 : 20*q);
        bool Active(double t) => t < 1000 + wait;
        return new()
        {
            ["Grid"] = Samples(c, c.Setpoint), ["Auto"] = new double[c.Count],
            ["Vac"] = Samples(c, t => Active(t) ? RatedV : 0), ["Iac"] = Samples(c, t => Active(t) ? RatedA * c.Level/100 : 0),
            ["Pac"] = Samples(c, t => Active(t) ? p : 0), ["Qac"] = new double[c.Count],
            ["Igrid"] = Samples(c, t => t < 1000 ? RatedA * Math.Abs(load.ActiveOffset)/100 : 0),
            ["PL"] = Samples(c, _ => p*(1+load.ActiveOffset/100d)),
            ["QL"] = Samples(c, _ => p), ["QC"] = Samples(c, _ => -p*(1+load.ReactiveOffset/100d))
        };
    }

    private double IslandTime(PcsSeries data)
    {
        double open = data.Edge("Grid", 0);
        var output = data.Channel("Iac");
        int index = output.Length;
        while (index > data.Index(open) && Math.Abs(output[index-1]) < RatedA*.01) index--;
        if (index == output.Length) throw new InvalidDataException("未持续降至 1% In 以下");
        return index * data.Condition.PeriodMs - open;
    }

    internal void AnalyzeIsland(List<PcsFinding> rows, PcsSeries data)
    {
        var c = data.Condition;
        bool balanced = c.Load == new PcsLoad(0,0);
        double open = data.Edge("Grid", 0);
        if (open != c.Events[0].AtMs || data.Flag("Auto").Contains(1d) ||
            data.Flag("Grid").Skip(data.Index(open)).Contains(1d))
            throw new InvalidDataException("复核开关断开时刻或自动并离网状态");
        double Mean(string key) => PcsSeries.Mean(data.Window(key, 0, open));
        double p = Mean("PL"), ql = Mean("QL"), qc = Mean("QC");
        if (p <= 0 || ql <= 0 || qc >= 0 || Mean("Pac") <= 0)
            throw new InvalidDataException("请核对 RLC 负载与功率方向");
        double qf = Math.Sqrt(Math.Abs(ql) * Math.Abs(qc)) / p;
        rows.Add(Metric(c.Id+" 品质因数", "式 (4)", qf, "1"));
        if (balanced && (qf is < .95 or > 1.05 || Math.Abs(Mean("Igrid")) >= .01*RatedA ||
            Math.Abs(ql+qc+Mean("Qac")) > RatedKW*.01))
            throw new InvalidDataException("平衡工况的品质因数、电网侧电流或无功不符");
        double baseP = RatedKW * c.Level/100;
        if (Math.Abs(Mean("Pac")-baseP) > .01*RatedKW ||
            Math.Abs(p / baseP - 1 - c.Load!.ActiveOffset/100d) > .005 ||
            Math.Abs((ql + qc + Mean("Qac")) / baseP + c.Load.ReactiveOffset/100d) > .005)
            throw new InvalidDataException("实测有功或无功偏差与表中工况不符");
        double? time;
        try { time = IslandTime(data); }
        catch (InvalidDataException) { time = null; }
        rows.Add(Timed(c.Id+" 保护时间", time, 2000, Category is "A1" or "A2"));
        if (Math.Abs(c.Load.ReactiveOffset) == 99) rows.Add(Pending(c.Id, "已至可表示负载边界，请复核趋势"));
    }
}
