using System.Globalization;
using System.Net;
using System.Text;

namespace Ate.Visual;

internal sealed partial record PcsReport
{
    private static string H(string? text) => WebUtility.HtmlEncode(text ?? "");
    private static string Label(string? text) => string.IsNullOrWhiteSpace(text) ? "未填写" : text;
    private static string N(double? value, string unit = "") => value.HasValue
        ? value.Value.ToString("G12", CultureInfo.InvariantCulture) + (unit == "" ? "" : " " + unit) : "—";
    private static string StateClass(string value) => value switch
    {
        "合格" => "pass", "超限" => "fail", "待复核" => "pending", _ => "muted"
    };

    private const string Head = """
        </title><style>
        @page{size:A4;margin:14mm}
        *{box-sizing:border-box}body{margin:0;color:#21344a;background:#eef2f6;font:15px/1.6 "Microsoft YaHei",sans-serif}
        main{margin:2em auto;max-width:1080px;padding:36px 46px;background:white;overflow-wrap:anywhere}
        header,footer,.bar{display:flex;justify-content:space-between;gap:16px;flex-wrap:wrap;align-items:center}
        header{border-bottom:3px solid #087365;padding-bottom:12px;color:#075641;letter-spacing:1px}
        header b{font-size:18px;letter-spacing:2px}h1{margin:20px 0 6px;font-size:28px}h2{border-left:5px solid #076eac;padding-left:10px;
        margin:28px 0 12px;font-size:19px;color:#123d63}h3{margin:20px 0 6px;font-size:16px}
        nav{padding:10px 0}nav a{display:inline-block;margin-right:1.4em}a{color:#005c97;text-decoration:underline}
        .muted,small,footer{color:#506681}small{font-size:.86em}.notice{background:#fff6df;padding:10px 14px;color:#7b4908}
        .fail{color:#b3202b}.pass{color:#096444}.pending{color:#9a5300}p{margin:6px 0}.bar{background:#e7f4f2;padding:12px 16px}
        table{width:100%;border-collapse:collapse;table-layout:fixed;margin:8px 0 14px;font-size:.94em}
        th,td{padding:7px 9px;text-align:left;border-bottom:1px solid #d7e1e9;font-variant-numeric:tabular-nums;vertical-align:top}
        th{background:#e6eef6;font-weight:600}tbody tr:nth-child(even){background:#f7f9fb}
        .num{width:7%}.status{width:11%}.read{width:19%}.item{width:27%}
        .hash{font:12px/1.5 monospace}footer{border-top:1px solid #95b3c9;margin-top:20px;padding-top:10px}
        h1,h2,h3,thead{break-after:avoid}tr,figure,.evidence{break-inside:avoid}
        figure{margin:15px 0;max-width:900px;border:1px solid #d7e1e9;padding:10px}svg{width:100%;display:block}
        figcaption{display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:8px}
        svg text{font:13px sans-serif;fill:#445c76}
        @media(max-width:780px){main{margin:0;padding:16px}body{font-size:13px}th,td{padding:5px 3px}}
        @media print{body{font-size:10pt;background:white}main{margin:0;padding:0}nav,.back{display:none}
        th,td{padding:1.3mm}h1{font-size:18pt}h2{font-size:13pt}h3{font-size:11pt}a{color:inherit;text-decoration:none}
        .page{break-before:page}thead{display:table-header-group}.hash{font-size:8pt}}
        </style></head><body><main id="top">
        """;

    internal string Html(HistoryReport report)
    {
        var b = new StringBuilder("<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>");
        b.Append(H(report.Title)).Append(Head);
        b.Append($"<header><b>ATE.NET　/　PCS</b><strong>记录复算　·　{H(report.Result)}</strong></header>")
            .Append($"<h1>{H(report.Title)}</h1><p>{H(report.Identity)}</p><p class='muted'>GB/T 34133—2023　检测方法　·　GB/T 34120—2023　技术要求　·　计算版 {H(Version)}</p>");
        foreach (var h in report.Headers) b.Append($"<small>{H(h.Name)}　{H(h.Value)}　　 </small>");
        b.Append("<p class='notice'>仅供复核。结果对应本次保存的输入和判据，仿真、回环与回放记录不能作为实物放行依据。</p>")
            .Append($"<p>型号　{H(Label(Plan.Session.Model))}　{H(Plan.Category)}　{H(Plan.Mode)}　{N(Plan.RatedKW,"kW")}　{(Plan.Outdoor ? "户外" : "户内")}　{(Plan.Factory ? "出厂" : "型式")}选项</p>")
            .Append($"<p class='bar'><strong>{H(Summary)}</strong><span>条件待补充 {Issues.Length} 项</span></p>");
        b.Append("<nav><a href='#items'>条款总览</a>");
        foreach (var field in Layout.Where(f => f.Visible))
            b.Append($"<a href='#s-{field.Key}'>{H(Sections[field.Key])}</a>");
        b.Append("<a href='#measurements'>复算明细</a></nav>");
        b.Append("<h2 id='items'>条款总览</h2><table><thead><tr><th class='item'>项目</th><th>方法 / 要求</th><th>来源</th><th>已录 / 工况</th><th>执行次数</th><th>结论</th></tr></thead><tbody>");
        foreach (var ch in Chapters)
        {
            string title = ch.Rows.Length == 0 ? H(ch.Heading) : $"<a href='#row-{ch.Rows[0].Id}'>{H(ch.Heading)}</a>";
            var item = ch.Item;
            string scope = item.Number > 56 ? "补充" : item.Listed(Plan.Mode, Plan.Factory) ? "表 19" : "自选";
            string note = item.Qualification(Plan) ?? "";
            b.Append($"<tr><td>{title}<br><small>{H(scope)}　{H(note)}</small></td><td>§{H(item.Method)} / §{H(item.Requirement)}</td>")
                .Append($"<td>{H(ch.Sources.Length == 0 ? "—" : ch.Sources)}</td><td>{ch.Coverage}</td><td>{ch.Executions}</td><td class='{StateClass(ch.Status)}'><b>{ch.Status}</b></td></tr>");
        }
        b.Append("</tbody></table>");
        if (Issues.Length > 0)
            b.Append($"<p class='notice'>{H(string.Join("。",Issues))}</p>");
        string[] hidden = Layout.Where(s => !s.Visible).Select(s => Sections[s.Key]).ToArray();
        if (hidden.Length > 0) b.Append($"<p class='muted'>当前模板省略　{H(string.Join("、",hidden))}</p>");
        foreach (var field in Layout.Where(f => f.Visible))
        {
            b.Append($"<h2 id='s-{field.Key}'>{H(Sections[field.Key])}</h2>");
            var size = b.Length;
            switch (field.Key)
            {
                case "lab": Conditions(b); break;
                case "instruments": Meters(b); break;
                case "checks": Evidence(b); break;
                case "charts": Charts(b); break;
                default: CaseSections(b,field.Key); break;
            }
            if (size == b.Length) b.Append("<p class='muted'>无对应记录</p>");
        }
        b.Append("<div id='measurements'></div>");
        var names = Chapters.SelectMany(ch => ch.Rows.Select(row => (row.Id,ch.Heading))).ToDictionary(r => r.Id,r => r.Heading);
        for (int i = 0; i < report.Pages.Length; ++i)
        {
            var rows = report.Pages[i];
            b.Append($"<section class='page'><h2>复算明细　{i+1} / {report.Pages.Length}</h2><p>{H(report.Identity)}　·　{H(report.Result)}</p>")
                .Append("<table><thead><tr><th class='num'>序</th><th class='item'>条款与测量</th><th class='read'>读数</th><th>判据或依据</th><th class='status'>状态</th></tr></thead><tbody>");
            foreach (var row in rows)
            {
                b.Append($"<tr id='row-{row.Id}'><td>{row.Id}</td><td>");
                if (names.TryGetValue(row.Id,out string? caption)) b.Append($"<small>{H(caption)}　{H(row.Step)}</small><br>");
                b.Append($"{H(row.Name)}</td><td title='{H(row.Raw)}'>{H(row.Value)} {H(row.Unit)}</td><td>{H(row.Limits)}</td>")
                    .Append($"<td class='{StateClass(row.Verdict)}'><b>{H(row.Verdict)}</b></td></tr>");
            }
            b.Append("</tbody></table>");
            var (passed,judged) = HistoryReport.Summary(rows);
            if (!report.HideSummary && judged > 0)
                b.Append($"<p>本页合格　<meter min=0 max={judged} value={passed}></meter>　{passed} / {judged}</p>");
            b.Append($"<small>{H(report.Precision)}　<a class='back' href='#top'>返回总览</a></small></section>");
        }
        return b.Append($"<footer>{H(report.Footer)}<span>{H(report.Reference)}</span></footer></main></body></html>").ToString();
    }

    private static void Table(StringBuilder b, params string[] labels)
    {
        b.Append("<table><thead><tr>");
        foreach (string label in labels) b.Append($"<th>{H(label)}</th>");
        b.Append("</tr></thead><tbody>");
    }

    private static void Row(StringBuilder b, params string[] values)
    {
        b.Append("<tr>");
        foreach (string value in values) b.Append($"<td>{H(value)}</td>");
        b.Append("</tr>");
    }

    private void Conditions(StringBuilder b)
    {
        var s = Plan.Session;
        Table(b,"试验信息","记录","试验信息","记录");
        Row(b,"试验日期",s.Date?.ToString("yyyy-MM-dd") ?? "未填写","场地",Label(s.Site));
        Row(b,"型号",Label(s.Model),"受试编号",Label(s.Serial));
        Row(b,"检查人",Label(s.Inspector),"技术资料",Label(s.Specification));
        Row(b,"检测方案",Label(s.Procedure),"安全措施文件",Label(s.SafetyPlan));
        Row(b,"环境温度",N(s.TemperatureC,"°C"),"相对湿度",N(s.HumidityPercent,"%"));
        Row(b,"大气压力",N(s.PressureKpa,"kPa"),"供电方式",s.PublicGrid ? "公共电网" : "模拟电网或独立");
        Row(b,"电气条件",Label(s.Electrical),"直流范围",$"{N(Plan.MinDcV)}–{N(Plan.MaxDcV,"V")}");
        Row(b,"额定交流电压",N(Plan.RatedV,"V"),"额定交流电流",N(Plan.RatedA,"A"));
        Row(b,"最大直流电流",N(Plan.MaxDcA,"A"),"最小功率",N(Plan.MinimumKW,"kW"));
        Row(b,"充电 / 放电上限",$"{Plan.ChargeLimitPercent} / {Plan.DischargeLimitPercent} %","辅助电源",N(Plan.AuxV,"V"));
        if (Chapters.Any(ch => ch.Item.Number is 12 or 13))
        {
            var r = Plan.Regulation;
            Row(b,"调差率",N(r.DroopPercent,"%"),"死区",N(r.DeadbandHz,"Hz"));
            Row(b,"惯性常数",N(r.InertiaSeconds,"s"),"变化率窗口",N(r.RateWindowMs,"ms"));
            Row(b,"低 / 高功率",$"{N(r.LowPercent)} / {N(r.HighPercent)} %","调节限幅",N(r.LimitPercent,"%"));
        }
        if (Chapters.Any(ch => ch.Item.Number == 14))
            Row(b,"感性无功",Plan.InductiveKvar == 0 ? "未声明" : N(Plan.InductiveKvar,"kvar"),
                "容性无功",Plan.CapacitiveKvar == 0 ? "未声明" : N(Plan.CapacitiveKvar,"kvar"));
        b.Append("</tbody></table>");
    }

    private void Meters(StringBuilder b)
    {
        var suggested = Plan.SuggestedRoles(Chapters.Where(ch => ch.Status != "停用").Select(ch => ch.Item.Number));
        if (suggested.Length > 0)
            b.Append($"<p>按项目核对专用设备或等效外部资料　{H(string.Join("、",suggested))}</p>");
        if (Plan.Instruments.Length == 0) return;
        Table(b,"仪器 / 型号","编号 / 证书","校准区间","能力","核对结果");
        foreach (var i in Plan.Instruments)
        {
            string info = string.Join("、",new[] { N(i.Accuracy,PcsInstrument.AccuracyUnit(i.Role)), N(i.ResponseUs,"µs"),
                N(i.BandwidthKhz,"kHz 带宽"),N(i.SampleKhz,"kHz 采样"),N(i.FrequencyErrorHz,"Hz 误差") }.Where(s => s != "—"));
            var issues = Plan.InstrumentIssues(i).ToArray();
            Row(b,i.Role + " / " + i.Model,i.Serial + " / " + i.Certificate,$"{i.Calibrated:yyyy-MM-dd} 至 {i.Expires:yyyy-MM-dd}",
                info,issues.Length == 0 ? "已核字段无异常" : string.Join("、",issues));
        }
        b.Append("</tbody></table>");
        foreach (var i in Plan.Instruments)
        {
            var fields = Plan.Capabilities(i.Role);
            if (fields.Length == 0) continue;
            b.Append($"<h3>{H(i.Role)}　{H(i.Serial)}</h3>");
            Table(b,"设备能力","要求","登记值","核对");
            foreach (var field in fields)
            {
                double? value = i.Capability(field.Key);
                Row(b,field.Label,field.Requirement,field.Reading(value),field.Matches(value) ? "符合" : "待核对");
            }
            b.Append("</tbody></table>");
        }
    }

    private void Evidence(StringBuilder b)
    {
        foreach (var ch in Chapters)
        {
            string scope = Plan.ReviewScope(ch.Item.Number);
            b.Append($"<h3>{H(ch.Heading)}</h3>");
            if (ch.Measurements.Length > 0)
            {
                Table(b,"专项测点","读数类型","原始值","报告编号");
                foreach (var row in ch.Measurements)
                    Row(b,row.Location,row.Spec.Label,
                        string.Join("　",row.Spec.Fields.Select((f,i) => f.Name + " " +
                            (f.Choices?[(int)row.Values[i]] ?? N(row.Values[i],f.Unit)))),row.Reference);
                b.Append("</tbody></table>");
            }
            Table(b,"检查项","结论 / 实测","检查与复核","材料编号 / 观测");
            foreach (var check in ch.Checks)
            {
                var entry = Plan.Evidence.FirstOrDefault(e => e.CheckId == check.Id);
                string prompt = check.Id + " " + check.Prompt;
                if (entry == null) { Row(b,prompt,"未提交","—","—"); continue; }
                string review = !entry.Applies(scope) ? "依据已改变" : Plan.Session.Date > entry.Date ? "日期待复核" :
                    string.IsNullOrWhiteSpace(entry.Reviewer) ? "未复核" : entry.Reviewer;
                Row(b,prompt,entry.Label + (entry.Reading == null ? "" : " " + N(entry.Reading,entry.Unit)),
                    $"{entry.Date:yyyy-MM-dd}　{entry.Inspector} / {review}",entry.Reference + "　" + entry.Observation);
                if (entry.Attachment is { } a)
                    b.Append($"<tr><td colspan='4'>附件　{H(a.Name)}　{a.Content.Length} B　<span class='hash'>SHA-256 {a.Hash}</span></td></tr>");
            }
            b.Append("</tbody></table>");
        }
    }
}
