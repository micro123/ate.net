using System.Globalization;
using System.Text;

namespace Ate.Visual;

internal sealed partial record PcsReport
{
    internal IEnumerable<(PcsChapter Chapter,PcsCase Case,string[] Channels)> Charts()
    {
        foreach (var ch in Chapters)
            foreach (var c in ch.Cases)
            {
                if (c.Capture == null || c.Count < 2) continue;
                var names = c.Capture.Mapping.Select(m => m.Channel).Where(name => Plots.Channel == "" || name == Plots.Channel).ToArray();
                if (names.Length == 0) continue;
                yield return (ch,c,names);
                if (!Plots.AllCases) break;
            }
    }

    private void Charts(StringBuilder b)
    {
        string range = Plots.AllCases ? "全部可用工况" : "各条款首个有记录的匹配工况";
        b.Append($"<p class='muted'>{range}　·　{H(Plots.Channel == "" ? "所有通道" : Plots.Channel)}　·　长记录按区间保留峰谷，计算使用完整数据。</p>");
        var selected = Charts().ToArray();
        if (selected.Length == 0) b.Append("<p>没有匹配的多点记录</p>");
        foreach (var (ch,c,names) in selected)
        {
            var data = c.Capture!.Unpack(c);
            foreach (string name in names) Chart(b, ch, c, name, data.Channel(name));
        }
    }

    internal static IEnumerable<int> Peaks(double[] samples, int pixels)
    {
        if (samples.Length <= 2 * pixels)
        {
            for (int i = 0; i < samples.Length; ++i) yield return i;
            yield break;
        }
        yield return 0;
        int start = 1;
        for (int k = 1; k <= pixels; k++)
        {
            int end = 1 + (int)((long)k * (samples.Length - 2) / pixels);
            int min = start, max = start;
            for (int i = start + 1; i < end; ++i)
            {
                if (samples[i] < samples[min]) min = i;
                if (samples[i] > samples[max]) max = i;
            }
            yield return Math.Min(min,max);
            if (max != min) yield return Math.Max(min,max);
            start = end;
        }
        yield return samples.Length - 1;
    }

    private static void Chart(StringBuilder b, PcsChapter ch, PcsCase c, string name, double[] values)
    {
        const int width = 660, height = 142;
        string unit = PcsCapture.Channels[name];
        bool target = name == c.TargetChannel && c.Events.Length != 0;
        bool marker = c.Capture!.Timing != null && c.Input!.Trigger != PcsTrigger.Immediate;
        double min = values.Min(), max = values.Max(), low = min, high = max;
        if (target)
        {
            low = Math.Min(Math.Min(low,c.Initial),c.Events.Min(e => e.Target));
            high = Math.Max(Math.Max(high,c.Initial),c.Events.Max(e => e.Target));
        }
        double end = c.Ordinal ? c.Count - 1 : c.DurationMs;
        static string F(double v) => v.ToString("0.##",CultureInfo.InvariantCulture);
        static string Tick(double v) => v.ToString("G6",CultureInfo.InvariantCulture);
        string X(double ms) => F(99 + width * (ms / end));
        string Y(double value)
        {
            double scale = Math.Max(Math.Abs(low), Math.Abs(high));
            double percent = low == high ? .5 : double.IsFinite(high-low) ? (value-low)/(high-low) :
                (value/scale - low/scale)/(high/scale - low/scale);
            return F(18 + height * (1 - percent));
        }
        string label = $"{ch.Heading}　/　{c.Id}　/　{name} ({unit})";
        b.Append($"<figure><figcaption><b>{H(label)}</b><small>{H(c.Capture.Source)}　{c.Count} 点　最小 {N(min)}　最大 {N(max)}</small></figcaption>")
            .Append($"<svg viewBox='0 0 800 206' role='img' aria-label='{H(label)}'><title>{H(label)}</title>");
        for (int i = 0; i <= 4; ++i)
        {
            double t = i / 4d;
            string x = X(t * end);
            b.Append($"<path d='M{x} 12 V166' stroke='#e1e9f0'/><text x='{x}' y='184' text-anchor='middle'>{Tick(t*end)}</text>");
        }
        foreach (double value in new[] {low,low * .5 + high * .5,high}.Distinct())
        {
            string y = Y(value);
            b.Append($"<path d='M99 {y} h{width}' stroke='#d2e0ea'/><text x='92' y='{y}' dy='4' text-anchor='end'>{Tick(value)}</text>");
        }
        b.Append($"<text x='430' y='202' text-anchor='middle'>{(c.Ordinal ? "测点序号" : "相对时间 (ms)")}</text>");
        if (marker)
            b.Append($"<path d='M{X(c.Input!.Before*c.PeriodMs)} 10 V166' stroke='#ac3859' stroke-dasharray='3 3'/>");
        if (target)
        {
            var previous = c.Initial;
            b.Append($"<polyline fill='none' stroke='#b56008' stroke-width='2' stroke-dasharray='6 4' points='99,{Y(previous)} ");
            foreach (var e in c.Events)
            {
                b.Append($"{X(e.AtMs)},{Y(previous)} {X(e.AtMs+e.RampMs)},{Y(e.Target)} ");
                previous = e.Target;
            }
            b.Append($"{X(end)},{Y(previous)}'/>");
        }
        b.Append("<polyline fill='none' stroke='#006b90' stroke-width='1.8' stroke-linejoin='round' points='");
        foreach (int i in Peaks(values,width / 2)) b.Append($"{X(i * c.PeriodMs)},{Y(values[i])} ");
        b.Append("'/></svg><small>蓝线　记录");
        if (target) b.Append("　　 橙色虚线　目标");
        if (marker) b.Append($"　　 红色虚线　触发 {N(c.Input!.Before*c.PeriodMs,"ms")}");
        b.Append("</small></figure>");
    }
}
