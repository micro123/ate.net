using SimpleSharp.TestEngine;

namespace Ate.Visual;

public sealed partial record PcsPlan
{
    internal void AnalyzeRipple(List<PcsFinding> rows, PcsCase[] expected,CancellationToken token=default)
    {
        bool current = expected[0].Item == 18;
        string name = current ? "电流纹波" : "电压纹波";
        double rating = current ? MaxDcA : MaxDcV;
        double max = current ? 3 : 2;
        Group(rows, "最大" + name, expected, series =>
        {
            var c = series.Condition;
            var rms = series.Channel(current ? "Iripple" : "Vripple");
            if (rms.Min() < 0) throw new InvalidDataException("交流分量有效值不能为负");
            double peak = rms.Max(), ratio = peak / rating * 100;
            rows.Add(Metric($"{c.Id} {c.DcV:G} V 交流分量", $"最大有效值 · {Array.IndexOf(rms, peak) * c.PeriodMs:G} ms",
                peak, current ? "A" : "V"));
            rows.Add(Metric($"{c.Id} {name}", current ? "Irms / Imax-dc" : "Urms / Umax-dc", ratio, "%"));
            return ratio;
        }, (title, v) => Limit(title, $"8.1.{(current ? 5 : 6)} ≤ {max}%", v, "%", v <= max),token);
    }

    internal void AnalyzeNoise(List<PcsFinding> rows, PcsCase[] expected,CancellationToken token=default)
    {
        double raw = double.NegativeInfinity;
        Group(rows, "最大修正声级", expected, series =>
        {
            var c = series.Condition;
            double peak = double.NegativeInfinity;
            string[] positions = ["前", "右", "后", "左"];
            for (int i = 0; i < positions.Length; i++)
            {
                double value = series.Channel("Noise")[i], background = series.Channel("Background")[i];
                double adjust = (value - background) switch
                {
                    > 10 => 0, >= 6 and <= 10 => -1, >= 4 and <= 5 => -2,
                    <= 3 => throw new InvalidDataException(positions[i] + " · 与背景差值须大于 3 dB"),
                    _ => throw new InvalidDataException(positions[i] + " · 差值未落入表 9 修正区间")
                };
                raw = Math.Max(raw, value);
                peak = Math.Max(peak, value + adjust);
                rows.Add(Metric($"{c.Id} {c.Mode} · {positions[i]}", $"实测 {value:G} · 背景 {background:G} · 修正 {adjust:G}",
                    value + adjust, "dB(A)"));
            }
            return peak;
        }, (title, v) =>
        {
            rows.Add(Metric("最大实测声级", "1 m · A 计权", raw, "dB(A)"));
            return v > 70 ? new PcsFinding(title, "8.1.13 需检查保护听力标志", TestVerdict.Indeterminate, v, "dB(A)") { Reviewable = true }
                : Limit(title, "8.1.13 未触发标志要求", v, "dB(A)", true);
        },token);
    }
}
