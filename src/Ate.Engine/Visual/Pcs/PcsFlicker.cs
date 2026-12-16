namespace Ate.Visual;

public sealed partial record PcsPlan
{
    private IEnumerable<PcsCase> FlickerCases()
    {
        const int period = 600000;
        foreach (int sign in new[] { 1,-1 })
        {
            string mode = sign > 0 ? "放电" : "充电";
            double pn = sign * RatedKW;
            yield return new("", 25, mode + "连续", 0, 10, 12 * period, period,
                Enumerable.Range(1, 9).Select(i => new PcsEvent(i * period, pn*(i+1)/10)).ToArray())
                { Initial = pn/10 };
            yield return new("", 25, mode + "启停", 0, 100, 24 * period, period,
                Enumerable.Range(0, 24).Select(i => new PcsEvent((i+.5)*period, i % 2 == 0 ? pn : 0)).ToArray());
        }
    }

    internal static double LongFlicker(ReadOnlySpan<double> values)
    {
        if (values.Length != 12) throw new InvalidDataException("每个长时闪变值需要 12 个短时值");
        double sum = 0;
        foreach (double value in values)
        {
            if (value < 0) throw new InvalidDataException("短时闪变值不能为负");
            sum += value*value*value;
        }
        return Math.Cbrt(sum/12);
    }

    internal static void AnalyzeFlicker(List<PcsFinding> rows, PcsSeries data)
    {
        var c = data.Condition;
        var pst = data.Channel("Pst");
        for (int i = 0; i < pst.Length; i++)
        {
            string condition = pst.Length == 12 ? $"{Math.Min(100, (i+1)*10)}% Pn" :
                $"第 {i/2+1} 次" + (i%2 == 0 ? "启动" : "停机");
            rows.Add(Metric($"{c.Id} Pst {i+1:00}", condition + " · 10 min", pst[i], "1"));
            if ((i+1)%12 == 0)
                rows.Add(Metric($"{c.Id} Plt {(i+1)/12}", "GB/T 12326 · 12 个 Pst", LongFlicker(pst.AsSpan(i-11, 12)), "1"));
        }
        rows.Add(External(c.Id, "请核对闪变仪、背景及接入点限值与统计周期"));
    }
}
