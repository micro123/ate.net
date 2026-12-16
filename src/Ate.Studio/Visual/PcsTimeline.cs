using Ate.Visual;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private PcsEvent? _event;
    private static ChartRange PcsAxis(IEnumerable<ChartSeries> series)
    {
        double low = series.Min(t => t.Data.Extent.Y.Minimum), high = series.Max(t => t.Data.Extent.Y.Maximum);
        double pad = high > low ? (high-low) * .08 : Math.Max(.01, Math.Abs(low) * .08);
        return new(low-pad, high+pad);
    }

    private void PcsTimeline(PcsPlan plan, PcsCase c, Panel list, Panel props)
    {
        string channel = c.TargetChannel, unit = PcsCapture.Channels[channel];
        if (c.Item == 36)
        {
            list.Add(Hint("噪声按测点记录，未定义时序。"));
            return;
        }
        list.Add(Hint($"{channel} ({unit})    {N(c.DurationMs / 1000)} s    采样周期 {N(c.PeriodMs)} ms    初值 {N(c.Initial)} {unit}"));
        List<ChartSeries> traces = [];
        if (c.Capture is { } record && record.Mapping.Any(m => m.Channel == channel))
            traces.Add(new("observed", record.Source, new SampledData(record.Unpack(c).Channel(channel), 0, c.PeriodMs / 1000), unit));
        if (c.Events.Length > 0)
        {
            var points = new List<ChartPoint> { new(0, c.Initial) };
            foreach (var e in c.Events)
            {
                points.Add(new(e.AtMs / 1000, points[^1].Y));
                points.Add(new((e.AtMs + e.RampMs) / 1000, e.Target));
            }
            points.Add(new(c.DurationMs / 1000, points[^1].Y));
            traces.Add(new("setpoint", "目标", new PointData(points.ToArray()), unit));
        }
        int selected = Array.FindIndex(c.Events, e => ReferenceEquals(e, _event));
        if (traces.Count > 0)
        {
            double start = 0, end = c.DurationMs;
            if (selected >= 0)
            {
                var e = c.Events[selected];
                start = Math.Max(0, e.AtMs - 5 * c.PeriodMs);
                end = Math.Min(end, e.AtMs + e.RampMs + Math.Max(500, 20 * c.PeriodMs));
                list.Add(Row("返回完整时序", () => Guard(() => { _event = null; Refresh(); })));
            }
            list.Add(new CartesianChart { Height = 220, Data = new(traces, "s"),
                Viewport = new(new(start / 1000, end / 1000), PcsAxis(traces)) });
        }
        if (c.Events.Length == 0) list.Add(Hint("没有指令事件。录入初值、时刻和目标值即可创建时序。"));
        if (c.Events.Length > 0)
        {
            const string columns = "72,*,1.2*,*,*";
            list.Add(PcsBand(SpecLine(columns, ["事件", "时刻 ms", $"目标 {unit}", "斜坡 ms", "保持 ms"])));
            for (int i = 0; i < c.Events.Length; i++)
            {
                var e = c.Events[i];
                double next = i+1 == c.Events.Length ? c.DurationMs : c.Events[i+1].AtMs;
                var button = Row($"{i+1:00}", () => Guard(() => { _event = e; Refresh(); }), i == selected);
                button.ToolTipText = "定位到指令时刻";
                list.Add(PcsLine(columns, button, PcsCell(N(e.AtMs)), PcsCell(N(e.Target)), PcsCell(N(e.RampMs)),
                    PcsCell(N(next-e.AtMs-e.RampMs))));
            }
        }
        if (c.Capture != null)
        {
            props.Add(Hint("工况已有记录，时序已冻结。可复制一份参数继续编辑。"),
                Row("复制并编辑时序", () => Guard(() => SetCase(plan, null, c with
                    { Capture = null, Id = PcsPlan.FreeId(c.Id, plan.Cases) }))));
            return;
        }
        if (selected >= 0) props.Add(Row("＋  切换到新增", () => Guard(() => { _event = null; Refresh(); })));
        var choice = Options(props, "目标通道", PcsCapture.Channels.Keys.ToArray(), channel);
        var initial = Field(props, "初值", N(c.Initial));
        var edit = selected >= 0 ? c.Events[selected] : null;
        double last = c.Events.Length == 0 ? 0 : c.Events[^1].AtMs + c.Events[^1].RampMs;
        var at = Field(props, "事件时刻 (ms)", N(edit?.AtMs ?? (c.Events.Length == 0 ? 0 : (last+c.DurationMs)/2)));
        var target = Field(props, "目标值", N(edit?.Target ?? c.Setpoint(last)));
        var ramp = Field(props, "斜坡时长 (ms)，阶跃填 0", N(edit?.RampMs ?? 0));
        void Save(PcsEvent? value)
        {
            var events = c.Events.Where(e => !ReferenceEquals(e, edit)).ToList();
            if (value != null) events.Add(value);
            var next = c with { Initial = Number(initial), Events = events.OrderBy(e => e.AtMs).ToArray(),
                TargetChannel = (string)choice.SelectedItem! };
            next.Validate(plan);
            _event = null;
            SetCase(plan, c, next);
        }
        props.Add(Key(edit == null ? "添加事件" : "更新事件", () => Guard(() => Save(new(Number(at), Number(target), Number(ramp))))));
        if (edit != null) props.Add(Row("删除事件", () => Guard(() => Save(null))));
        props.Add(Hint("时刻相对记录起点。最后一个目标维持到记录结束。与预设不同的工况需单独复核。"));
    }
}
