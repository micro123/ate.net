using System.Text;

namespace Ate.Visual;

internal sealed partial record PcsReport
{
    private void CaseSections(StringBuilder b, string section)
    {
        foreach (var ch in Chapters)
        {
            var list = ch.Cases.Where(c => section switch
            {
                "mapping" => c.Capture != null || c.Input != null,
                "events" => c.Events.Length > 0, "rules" => c.Rules.Length > 0, _ => true
            }).ToArray();
            if (list.Length == 0) continue;
            b.Append($"<h3>{H(ch.Heading)}　<small>{ch.Status}　{ch.Coverage}</small></h3>");
            foreach (var c in list)
            {
                switch (section)
                {
                    case "cases": Condition(b,c); break;
                    case "mapping": Mapping(b,c); break;
                    case "events": Timeline(b,c); break;
                    case "rules": Rules(b,c); break;
                }
            }
        }
    }

    private static void Condition(StringBuilder b, PcsCase c)
    {
        b.Append($"<div class='evidence'><p><b>{H(c.Id)}</b>　{H(c.Description)}　");
        b.Append(c.Ordinal ? $"{c.Count} 个测点" : $"{N(c.DurationMs,"ms")}　周期 {N(c.PeriodMs,"ms")}　{c.Count} 帧");
        if (c.Ride is { } ride) b.Append($"　{H(ride.Fault)}　增益 {N(ride.Gain)}　轮次 {ride.Repeat}");
        if (c.Load is { } load) b.Append($"　有功偏差 {load.ActiveOffset}%　无功偏差 {load.ReactiveOffset}%");
        if (c.Capture is not { } cap) { b.Append("　待记录</p></div>"); return; }
        b.Append($"　{H(cap.Source)}　{H(cap.Clock)}</p><small>{H(cap.TimeColumn)} ({H(cap.TimeUnit)})　起点 {N(cap.StartMs,c.Ordinal ? "" : "ms")}");
        if (cap.Timing is { } time)
            b.Append($"　采集开始 {time.Started:yyyy-MM-dd HH:mm:ss zzz}　最大时基偏差 {N(time.MaxErrorMs,"ms")}");
        string source = cap.Source switch
        {
            "文件回放" => "源文件", "仿真" => "模拟数据", _ => "解码帧"
        };
        b.Append($"</small><div class='hash'>{source} SHA-256　{cap.SourceHash}<br>保存数据 SHA-256　{cap.Checksum}");
        if (cap.Timing is { } t)
            b.Append($"<br>时间戳 SHA-256　{t.Hash}<br>点表 SHA-256　{t.Recipe}");
        b.Append("</div></div>");
    }

    private static void Mapping(StringBuilder b, PcsCase c)
    {
        b.Append($"<p><b>{H(c.Id)}</b>　{H(c.Capture?.Source ?? "待采集")}</p>");
        var input = c.Capture == null || c.Capture.Timing != null ? c.Input : null;
        if (input != null)
        {
            string mode = input.Poll ? $"　站号 {input.UnitId}　功能码 {input.Function:00}" : "";
            if (input.Protocol == PcsProtocol.ModbusRtu) mode += $"　{input.Baud}　{input.SerialMode}";
            string trigger = input.Trigger == PcsTrigger.Immediate ? "立即" :
                $"{input.TriggerChannel} {input.Trigger} {N(input.Threshold)}　预触发 {input.Before} 帧";
            b.Append($"<small>{input.Protocol}{mode}　时钟 {H(input.TimeBase)}　触发 {H(trigger)}　容差 {N(input.TolerancePercent,"%")}</small>");
        }
        Table(b,"原始列 / 地址","工程通道","源 / 目标单位","比例","偏置","数据格式");
        var mappings = c.Capture?.Mapping ?? input!.Maps();
        foreach (var m in mappings)
        {
            var point = input?.Points.FirstOrDefault(p => p.Channel == m.Channel);
            Row(b,m.Source,m.Channel,m.Unit + " / " + PcsCapture.Channels[m.Channel], N(m.Scale),N(m.Offset),
                point == null || input?.Protocol == PcsProtocol.TimedTcp ? "数值" : point.Format + " " + point.Order);
        }
        b.Append("</tbody></table>");
    }

    private static void Timeline(StringBuilder b, PcsCase c)
    {
        string unit = PcsCapture.Channels[c.TargetChannel];
        b.Append($"<p><b>{H(c.Id)}</b>　{H(c.TargetChannel)}　初始 {N(c.Initial,unit)}</p>");
        Table(b,"事件时刻 (ms)","目标 (" + unit + ")","斜坡时长 (ms)");
        foreach (var e in c.Events) Row(b,N(e.AtMs),N(e.Target),N(e.RampMs));
        b.Append("</tbody></table>");
    }

    private static void Rules(StringBuilder b, PcsCase c)
    {
        b.Append($"<p><b>{H(c.Id)}</b></p>");
        Table(b,"判据 / 通道","统计量","窗口 (ms)","参考值 / 容差","判定范围");
        foreach (var r in c.Rules)
        {
            Row(b,r.Name + " / " + r.Channel,r.Label,$"[{N(r.StartMs)}, {N(r.EndMs)})",
                N(r.Reference) + " / " + N(r.Tolerance), r.Range + " " + r.Unit);
            if (r.Bounds.Length > 0)
            {
                string values = string.Join("　",r.Bounds.Select(p => $"{N(p.AtMs)} ms [{N(p.Low)}, {N(p.High)}]"));
                b.Append($"<tr><td colspan='5'>包络　{H(values)}</td></tr>");
            }
        }
        b.Append("</tbody></table>");
    }
}
