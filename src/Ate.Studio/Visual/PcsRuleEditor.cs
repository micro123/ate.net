using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed partial class VisualDesk
{
    private PcsRule? _rule;
    private sealed class EditableRows : Panel
    {
        internal void Remove(Control row) => RemoveChild(row);
    }

    private void PcsRuleEditor(PcsPlan plan, PcsCase c, Panel list, Panel props)
    {
        var editing = c.Rules.FirstOrDefault(r => ReferenceEquals(_rule, r));
        var data = c.Capture?.Unpack(c);
        string[] keys = data?.Columns.Keys.ToArray() ?? plan.RequiredChannels(c);
        string[] all = [..keys, ..PcsCapture.Channels.Keys.Except(keys)];
        list.Add(Hint("自定义判据会追加到条款结果。时间窗含起点、不含终点。留空上下限即可只记录读数。"));
        if (c.Rules.Length > 0)
        {
            const string cols = "1.4*,*,1.4*,*,*,0.8*";
            list.Add(PcsBand(SpecLine(cols, ["名称", "通道", "统计量", "限值", "结果", "判定"])));
            foreach (var rule in c.Rules)
            {
                var f = data == null ? null : rule.Evaluate(data, default);
                var link = Row(rule.Name, () => Guard(() => { _rule = rule; Refresh(); }), editing == rule);
                link.ToolTipText = rule.Name;
                list.Add(PcsLine(cols, link, PcsCell(rule.Channel), PcsCell(rule.Label), PcsCell(rule.Range),
                    PcsCell(f?.Reading ?? "无记录"), PcsCell(f?.Status ?? "待复核", f?.Verdict switch
                    {
                        TestVerdict.Pass => 0x00694C, TestVerdict.Fail => 0xBA2735, _ => 0x526477
                    })));
            }
        }
        if (editing != null) props.Add(Row("＋  新建判据", () => Guard(() => { _rule = null; Refresh(); })));
        int suffix = 1;
        while (c.Rules.Any(r => r.Name == $"判据 {suffix}")) suffix++;
        var name = Field(props, "判据名称", editing?.Name ?? $"判据 {suffix}");
        var channel = Options(props, "通道", all, editing?.Channel ?? all[0]);
        var kinds = Enum.GetValues<PcsStatistic>();
        var stat = Options(props, "统计量", kinds.Select(PcsRule.LabelFor).ToArray(), editing?.Label ?? "均值");
        var start = Field(props, "起点 (ms)", N(editing?.StartMs ?? 0));
        var end = Field(props, "终点 (ms)", N(editing?.EndMs ?? c.DurationMs));
        var options = new Panel { Spacing = 5 };
        var target = Field(options, "参考值", N(editing?.Reference ?? 0));
        var tolerance = Field(options, "允许偏差 (±)", N(editing?.Tolerance ?? 0));
        var limits = new Panel { Spacing = 5 };
        var low = Field(limits, "下限", editing?.Low is { } lo ? N(lo) : "");
        var high = Field(limits, "上限", editing?.High is { } hi ? N(hi) : "");
        var label = Hint("");
        var envelope = new Panel { Spacing = 4 };
        const string band = "*,*,*,80";
        envelope.Add(Section("包络拐点   ·   两点间线性插值"), PcsBand(SpecLine(band, ["时刻 ms", "下界", "上界", ""])));
        var points = new EditableRows { Spacing = 3 };
        var chart = new CartesianChart { Height = 210, Visible = false };
        List<(Grid Row, Func<PcsBandPoint> Read)> inputs = [];
        void AddPoint(PcsBandPoint? source)
        {
            TextBox Box(double? v) => new() { Height = 32, Text = v.HasValue ? N(v.Value) : "" };
            var at = Box(source?.AtMs);
            var lower = Box(source?.Low);
            var upper = Box(source?.High);
            Grid? row = null;
            row = PcsLine(band, at, lower, upper, Row("删除", () => Guard(() =>
            {
                inputs.RemoveAll(p => p.Row == row);
                points.Remove(row!);
                chart.Visible = false;
            })));
            points.Add(row);
            inputs.Add((row, () => new(Number(at), Number(lower), Number(upper))));
        }
        PcsBandPoint[] initial = editing is { Bounds.Length: > 0 } ? editing.Bounds :
            [new(0, 0, 1), new(c.DurationMs, 0, 1)];
        foreach (var point in initial) AddPoint(point);
        PcsStatistic Current() => kinds[stat.SelectedIndex];
        string KeyName() => all[channel.SelectedIndex];
        void Update()
        {
            var kind = Current();
            bool timing = kind is PcsStatistic.Above or PcsStatistic.Below or PcsStatistic.Hold or PcsStatistic.Stable;
            bool moving = kind is PcsStatistic.MovingMean or PcsStatistic.MovingRms;
            options.Visible = timing || moving;
            ((TextBlock)options.Children[0]).Text = moving ? "滑动窗宽 (ms)" : $"参考值 ({PcsCapture.Channels[KeyName()]})";
            tolerance.Visible = options.Children[2].Visible = kind is PcsStatistic.Hold or PcsStatistic.Stable;
            envelope.Visible = kind == PcsStatistic.Envelope;
            limits.Visible = !envelope.Visible;
            chart.Visible = false;
            label.Text = $"输出单位    {PcsRule.OutputUnit(kind, KeyName())}    输入单位    {PcsCapture.Channels[KeyName()]}";
        }
        static double? Optional(TextBox field) => string.IsNullOrWhiteSpace(field.Text) ? null : Number(field);
        PcsRule Read()
        {
            bool bandRule = Current() == PcsStatistic.Envelope;
            var rule = new PcsRule(name.Text.Trim(), KeyName(), Current(), Number(start), Number(end),
                bandRule ? null : Optional(low), bandRule ? null : Optional(high),
                options.Visible ? Number(target) : 0, tolerance.Visible ? Number(tolerance) : 0)
            {
                Bounds = bandRule ? inputs.Select(p => p.Read()).OrderBy(p => p.AtMs).ToArray() : []
            };
            rule.Validate(c);
            return rule;
        }
        envelope.Add(points, Row("＋  添加拐点", () => Guard(() => AddPoint(null))),
            Row("预览包络", () => Guard(() =>
            {
                var rule = Read();
                var series = new List<ChartSeries>();
                double scale = c.DurationMs >= 10000 ? 1000 : 1;
                if (data?.Columns.TryGetValue(rule.Channel, out var values) == true)
                    series.Add(new("measured", rule.Channel, new SampledData(values, 0, c.PeriodMs / scale), rule.Unit));
                PointData Line(bool upper) => new(rule.Bounds.Select(p => new ChartPoint(p.AtMs / scale, upper ? p.High : p.Low)).ToArray());
                series.Add(new("low", "下界", Line(false), rule.Unit));
                series.Add(new("high", "上界", Line(true), rule.Unit));
                chart.Data = new(series, scale == 1 ? "ms" : "s");
                chart.Viewport = new(new(rule.StartMs / scale, rule.EndMs / scale), PcsAxis(series));
                chart.Visible = true;
            })), chart);
        channel.SelectionChanged += (_, _) => Update();
        stat.SelectionChanged += (_, _) => Update();
        list.Add(label, envelope);
        Update();
        void Commit(PcsRule? next)
        {
            var rules = c.Rules.ToList();
            if (editing == null) rules.Add(next!);
            else if (next == null) rules.Remove(editing);
            else rules[rules.IndexOf(editing)] = next;
            _rule = null;
            SetCase(plan, c, c with { Rules = [..rules] });
        }
        props.Add(options, limits, Key(editing == null ? "添加判据" : "更新判据", () => Guard(() => Commit(Read()))));
        if (editing != null) props.Add(Row("删除判据", () => Guard(() => Commit(null))));
    }
}
