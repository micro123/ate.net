using SimpleSharp.TestEngine;

namespace Ate.Visual;

public sealed partial record PcsPlan
{
    public int ChargeLimitPercent { get; init; } = 100;
    public int DischargeLimitPercent { get; init; } = 100;

    private IEnumerable<PcsCase> OutputCases()
    {
        for (int level = -ChargeLimitPercent; level <= DischargeLimitPercent; level += 10)
            foreach (string mode in new[] { "感性极限", "容性极限" })
                yield return new("", 10, mode, 0, level, 120000, 20, []) { Initial = level / 100d * RatedKW };
    }

    // GB/T 34120 figure 2, required solid circle. Do not extrapolate a Q limit beyond ±Pn.
    internal double QBoundary(double p) => RatedKW * Math.Sqrt(Math.Max(0, 1 - Math.Pow(p / RatedKW, 2)));

    private Dictionary<string,double[]> OutputSignals(PcsCase c)
    {
        double magnitude = QBoundary(c.Initial) + .01 * RatedKW;
        return new()
        {
            ["Pac"] = Samples(c, _ => c.Initial),
            ["Qac"] = Samples(c, _ => c.Mode == "感性极限" ? magnitude : -magnitude)
        };
    }

    internal void AnalyzeOutput(List<PcsFinding> rows, PcsSeries data)
    {
        var c = data.Condition;
        double p = PcsSeries.Mean(data.Window("Pac", 60000));
        double q = PcsSeries.Mean(data.Window("Qac", 60000));
        rows.Add(Metric(c.Id + " P60s", "末 60 s", p, "kW"));
        rows.Add(Metric(c.Id + " Q60s", "末 60 s", q, "kvar"));
        if (Math.Abs(p - c.Initial) > RatedKW * .01)
            rows.Add(Pending(c.Id, "实际有功偏离工况超过 1% Pn，请核对设定"));
        if (Math.Abs(p) > RatedKW + RatedKW * 1e-10)
        {
            rows.Add(new(c.Id + " 推荐范围", "图 2 实线以外", Text: "另核产品曲线"));
            return;
        }
        bool positive = c.Mode == "感性极限";
        double reference = (positive ? 1 : -1) * QBoundary(p);
        double diff = q - reference;
        rows.Add(Metric(c.Id + " Qref", "图 2 · 实线", reference, "kvar"));
        rows.Add(Limit(c.Id + " Q60s − Qref", positive ? "9.1 > 0" : "9.1 < 0", diff, "kvar", positive ? diff > 0 : diff < 0));
    }
}
