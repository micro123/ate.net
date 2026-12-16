using SimpleSharp.TestEngine;

namespace Ate.Visual;

public sealed partial record PcsPlan
{
    public double AuxV { get; init; } = 220;

    private PcsCase AuxiliaryCase() => new("", 56, "外部供电", 0, 100, 600000, 200,
        [new(120000, .8 * AuxV), new(240000, 1.15 * AuxV), new(360000, AuxV)])
        { Initial = AuxV, TargetChannel = "Uaux" };

    internal void AnalyzeAuxiliary(List<PcsFinding> rows, PcsSeries data)
    {
        var c = data.Condition;
        var run = data.Flag("Run");
        string[] names = ["额定", "80%", "115%", "额定充电", "额定放电"];
        for (int i = 0; i < names.Length; i++)
        {
            int start = i*120000, end = start+120000;
            double v = c.Setpoint(start);
            double mean = PcsSeries.Mean(data.Window("Uaux", start, end));
            string caption = $"{c.Id} {names[i]}";
            rows.Add(Metric(caption, $"目标 {v:G6} V · 2 min", mean, "V"));
            if (Math.Abs(mean-v) > AuxV*.01 || Math.Abs(PcsSeries.Mean(data.Window("Pac", start, end))
                - (i == 3 ? -RatedKW : RatedKW)) > RatedKW * .01)
                rows.Add(Pending(caption, "请核对供电、功率和方向，预筛偏差 1%"));
            bool stable = Array.IndexOf(run, 0d, data.Index(start), data.Index(end)-data.Index(start)) < 0;
            rows.Add(new(caption+" 状态", "10.2.1", stable ? TestVerdict.Pass : TestVerdict.Fail, Text: stable ? "持续运行" : "运行中断"));
        }
        if (Category != "B3") rows.Add(External(c.Id+" 10.2.2", "请关联故障穿越期间辅助供电稳定性证据"));
    }
}
