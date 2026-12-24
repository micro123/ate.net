using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed record ReportField(string Key, bool Visible);

public sealed record ReportTemplate(int Format, string Title, int PageSize, int? Decimals, ReportField[] Fields)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Footer { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HideSummary { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReportField[]? PcsSections { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Visual.PcsPlots? Plots { get; init; }

    private static readonly JsonSerializerOptions Options = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true, WriteIndented = true
    };

    internal static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        ["station"] = "工位", ["start"] = "开始 UTC", ["finish"] = "结束 UTC",
        ["retest"] = "复测组", ["traces"] = "波形数", ["batch"] = "批次"
    };
    public static ReportTemplate Default => new(1, "仿真测试报告", 8, null,
        Labels.Keys.Select(k => new ReportField(k, k is "station" or "start" or "retest")).ToArray());

    internal ReportTemplate Validate()
    {
        if (Format != 1 || Fields == null || Fields.Length != Labels.Count ||
            Fields.Any(f => f?.Key == null || !Labels.ContainsKey(f.Key)) || Fields.DistinctBy(f => f.Key).Count() != Fields.Length)
            throw new InvalidDataException("报告格式或字段绑定无效。");
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > 64 || Title.Any(char.IsControl))
            throw new InvalidDataException("标题应为 1 至 64 个可见字符。");
        if (Footer != null && (Footer.Length > 80 || Footer.Any(char.IsControl)))
            throw new InvalidDataException("页脚最多 80 个可见字符。");
        if (PageSize is < 1 or > 16 || Decimals is < 0 or > 9)
            throw new InvalidDataException("每页 1 至 16 项，小数位数 0 至 9 或原值。");
        if (PcsSections is { } sections && (sections.Length != Visual.PcsReport.Sections.Count ||
            sections.Any(f => f?.Key == null || !Visual.PcsReport.Sections.ContainsKey(f.Key)) ||
            sections.DistinctBy(f => f.Key).Count() != sections.Length))
            throw new InvalidDataException("报告章节缺失、重复或无效");
        if (Plots != null && (Plots.Channel == null || Plots.Channel != "" && !Visual.PcsCapture.Channels.ContainsKey(Plots.Channel)))
            throw new InvalidDataException("报告曲线的通道无效");
        return this;
    }

    internal static ReportTemplate Open(string path)
    {
        if (new FileInfo(path).Length > 16384) throw new InvalidDataException("报告模板过大。");
        return JsonSerializer.Deserialize<ReportTemplate>(File.ReadAllBytes(path), Options)?.Validate()
            ?? throw new InvalidDataException("报告模板为空。");
    }

    internal void Save(string path) => WriteNew(path, JsonSerializer.SerializeToUtf8Bytes(Validate(), Options));

    internal static void WriteNew(string path, byte[] data)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, data);
            File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

public sealed record ReportLine(int Id, string Name, string Value, string Unit, string Limits, string Verdict, string Raw)
{
    internal string? Node { get; init; }
    internal string? Step { get; init; }
    internal string? Component { get; init; }
}
internal sealed record ReportHeader(string Name, string Value);
internal sealed record HistoryReport(string Title, string Identity, string Result, string Reference, string Precision,
    ReportHeader[] Headers, ReportLine[][] Pages, string? Footer = null, bool HideSummary = false)
{
    internal const string Missing = "〔缺失〕";
    internal Visual.PcsReport? Pcs { get; init; }
    internal RunKey? Origin { get; init; }
    internal string Source { get; init; } = "仅仿真";
    internal Visual.PanelImage[] PanelImages { get; init; } = [];
    internal Components.ClauseSummary[] Clauses { get; init; } = [];

    internal static HistoryReport Build(ReportTemplate template, RunKey key, ArchivedRun record)
    {
        template.Validate();
        var run = record.Run;
        bool local = RunData.LocalMeasurement(run) && record.Snapshot?.DeviceRoles != null;
        if (!run.Simulation && !local || run.StationRunId != key.Run || !record.IntegrityVerified || !record.ReportVerified)
            throw new InvalidDataException("仅接受来源可识别、证据完整且原报告已核验的测试记录。");
        var plan = PlanIdentity.Of(run);
        static string Timestamp(DateTimeOffset stamp) => stamp.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var headers = template.Fields.Where(f => f.Visible).Select(f => new ReportHeader(ReportTemplate.Labels[f.Key], f.Key switch
        {
            "station" => run.StationId, "start" => Timestamp(run.StartedAt), "finish" => Timestamp(run.FinishedAt),
            "retest" => run.RetestGroupId?.ToString("N") ?? Missing, "batch" => key.Batch.ToString("N"),
            "traces" => record.Traces.Length.ToString(CultureInfo.InvariantCulture), _ => throw new InvalidDataException()
        })).ToArray();

        var rows = new List<ReportLine>();
        static string Raw(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        string Format(double v) => template.Decimals is { } d ? v.ToString("F" + d, CultureInfo.InvariantCulture) : Raw(v);
        static string Verdict(TestVerdict v) => v switch { TestVerdict.Pass => "合格", TestVerdict.Fail => "超限", _ => "待复核" };
        void Add(string label, string unit, double value, double? low, double? high, TestVerdict verdict)
        {
            if (!double.IsFinite(value) || high is { } max && !double.IsFinite(max) ||
                low is { } min && (!double.IsFinite(min) || high == null || min > high))
                throw new InvalidDataException("历史数值或限值异常。");
            string limits = high == null ? "—" : low is { } l ? $"[{Raw(l)}, {Raw(high.Value)}]" : $"≤ {Raw(high.Value)}";
            rows.Add(new(rows.Count + 1, string.IsNullOrWhiteSpace(label) ? Missing : label, Format(value),
                string.IsNullOrWhiteSpace(unit) ? Missing : unit, limits, high == null ? "仅记录" : Verdict(verdict), Raw(value)));
        }
        if (run.PlanId is "script-bench" or Visual.VisualRun.PlanId)
        {
            foreach (var step in run.Steps)
            {
                if (Scripts.ScriptBench.ReadStep(run.PlanId,step) is { } m) Add(m.Label,m.Unit,m.Value,m.Low,m.High,m.Verdict);
                var title = step.Outputs.GetValueOrDefault("title")?.Text;
                if (step.Outputs.GetValueOrDefault("omitted")?.Text is { } reason)
                    rows.Add(new(rows.Count + 1, title ?? Missing, "—", "—", reason, "未执行", ""));
                bool inspection = step.Outputs.ContainsKey("basis");
                foreach (var line in Components.ComponentLine.Read(step.Outputs))
                {
                    string node = step.Outputs["node"].Text!;
                    string label = inspection || line.Name.StartsWith(title + " · ",StringComparison.Ordinal) ?
                        line.Name : title + " · " + line.Name;
                    rows.Add(new ReportLine(rows.Count+1,label,line.Number is { } n ? Format(n) : line.Text,
                        line.Unit,line.Rule,line.Status,line.Number is { } raw ? Raw(raw) : line.Text)
                        { Component=node,Node=inspection ? node : null,Step=step.Invocation.StepPath });
                }
                foreach (var f in Visual.PcsFinding.Read(step.Outputs))
                    rows.Add(new ReportLine(rows.Count + 1, f.Name, f.Value is { } v ? Format(v) : f.Text, f.Unit, f.Rule, f.Status,
                        f.Value is { } value ? Raw(value) : f.Text)
                        { Node = step.Outputs["node"].Text, Step = step.Invocation.StepPath });
            }
        }
        else
        {
            if (run.Steps.FirstOrDefault(s => s.Invocation.StepPath == "main/statistics") is { } stats &&
                stats.Outputs.TryGetValue("rms", out var rms) && stats.Inputs.TryGetValue("maximumRms", out var max))
                Add("RMS", "V", rms.Number, null, max.Number, stats.Verdict);
            foreach (var m in Metric.Results(run))
                Add(Metric.All.Single(x => x.Id == m.Id).Label, m.Unit, m.Value, m.Low, m.High, m.Verdict);
        }
        var pages = rows.Chunk(template.PageSize).ToArray();
        string status = run.State == TestRunState.Completed ? Verdict(run.Verdict) : "待复核";
        var digits = template.Decimals is { } places ? $"显示 {places} 位小数" : "原值";
        string version = run.Purpose == TestRunPurpose.LiveDebug && !run.Inputs.ContainsKey("packageId") ?
            "草稿" : "v" + plan.Version;
        var pcs = Visual.PcsReport.From(record,rows,template);
        string purpose = pcs == null ? run.Purpose.ToString() : run.Purpose == TestRunPurpose.LiveDebug ? "Studio 调试" : "Runner 复算";
        string state = pcs == null ? run.State.ToString() : run.State == TestRunState.Completed ? "已完成" : "未完成";
        string source = local ? "本机实测" : "仅仿真";
        if (run.Inputs.GetValueOrDefault("coverage")?.Text is { } coverage)
            status = "部分运行 " + coverage + "    " + (run.Verdict == TestVerdict.Fail ? "已选项超限" : "整套未判定");
        string reportTitle = local && template.Title == ReportTemplate.Default.Title ? "实测报告" : template.Title;
        return new(reportTitle, $"{plan.Project} {version}    /    {run.DutId}    /    {purpose}",
            $"{state}    ·    {status}", $"运行 {key.Run:N}    工程摘要 {plan.Digest}",
            $"{digits}，判定沿用历史记录", headers, pages.Length == 0 ? [[]] : pages, template.Footer, template.HideSummary)
            { Origin = key, Source = source, Pcs = pcs, Clauses=Components.ClauseSummary.Read(run), PanelImages=record.PanelImages };
    }

    internal static (int Passed, int Judged) Summary(ReportLine[] rows) =>
        (rows.Count(x => x.Verdict == "合格"), rows.Count(x => x.Verdict is "合格" or "超限"));

    internal string Html()
    {
        if (Pcs != null) return Pcs.Html(this);
        static string H(string s) => WebUtility.HtmlEncode(s);
        var builder = new StringBuilder("<!doctype html><html lang=\"zh-CN\"><meta charset=\"utf-8\"><title>")
            .Append(H(Title)).Append("""
                </title><style>
                @page {size:A4;margin:14mm}
                body{font:10pt/1.5 "Microsoft YaHei",sans-serif;color:#202e41;margin:0;background:#edf1f5}
                section{margin:1em auto;padding:4%;max-width:182mm;background:white;overflow-wrap:anywhere}
                header,footer{display:flex;justify-content:space-between;gap:1em;color:#12559e}
                h1{margin:.5em 0;font-size:16pt}p{margin:.5em 0}span{display:inline-block;margin-right:1.5em}
                table{width:100%;border-collapse:collapse;margin:1em 0;table-layout:fixed}
                th,td{padding:1.6mm;border-bottom:1px solid #dbe2eb;text-align:left;font-variant-numeric:tabular-nums}
                th{background:#e7effa}tr{break-inside:avoid}td:last-child{font-weight:bold}small{color:#485a70}
                @media print{body{background:white}section{padding:0;margin:0}section+section{break-before:page}}
                </style><body>
                """);
        for (int i = 0; i < Pages.Length; i++)
        {
            builder.Append($"<section><header><b>ATE.NET　{H(Source)}</b><b>{H(Result)}</b></header><h1>{H(Title)}</h1>")
                .Append($"<p>{H(Identity)}</p><p>");
            foreach (var field in Headers) builder.Append($"<span>{H(field.Name)}　{H(field.Value)}</span>");
            if (i == 0 && Clauses.Length > 0)
            {
                builder.Append("</p><p><b>").Append(H(Components.ClauseSummary.Summary(Clauses))).Append("</b>");
                foreach (var clause in Clauses)
                    builder.Append("<br>").Append(H($"{clause.Library} · {clause.Clause} {clause.Title}    {clause.Status}    执行 {clause.Executions} 次    含复核项 {clause.Reviews} 次"));
            }
            builder.Append("</p><table><thead><tr><th style=\"width:6%\">序</th><th>测试项</th><th>测量值</th>")
                .Append("<th style=\"width:11%\">单位</th><th>限值</th><th style=\"width:11%\">判定</th></tr></thead><tbody>");
            foreach (var line in Pages[i])
                builder.Append($"<tr><td>{line.Id}</td><td>{H(line.Name)}</td><td title=\"{H(line.Raw)}\">{H(line.Value)}</td>")
                    .Append($"<td>{H(line.Unit)}</td><td>{H(line.Limits)}</td><td>{H(line.Verdict)}</td></tr>");
            if (Pages[i].Length == 0) builder.Append("<tr><td colspan=\"6\">无测量结果</td></tr>");
            builder.Append("</tbody></table>");
            if (i == Pages.Length - 1)
                foreach (var shot in PanelImages)
                    builder.Append("<figure style=\"margin:1em 0;break-inside:avoid\"><figcaption>")
                        .Append(H(shot.Title + " · " + shot.Control)).Append("</figcaption>")
                        .Append($"<img style=\"max-width:100%\" alt=\"{H(shot.Title)}\" src=\"data:image/png;base64,")
                        .Append(Convert.ToBase64String(shot.Png)).Append("\"><br><small>")
                        .Append($"附件 {shot.Artifact:N}</small></figure>");
            var (passed, judged) = Summary(Pages[i]);
            if (!HideSummary && judged > 0)
                builder.Append($"<p>本页合格　<meter min=0 max={judged} value={passed}></meter>　{passed} / {judged}</p>");
            if (Footer != null) builder.Append($"<p>{H(Footer)}</p>");
            builder.Append($"<footer>{H(Precision)}<b>第 {i + 1} / {Pages.Length} 页</b></footer>")
                .Append($"<small>{H(Reference)}</small></section>");
        }
        return builder.Append("</body></html>").ToString();
    }

    internal async Task ExportAsync(string storage, RunKey key, ReportTemplate template, string path,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var record = await new RunArchive(storage).ReadAsync(key);
        token.ThrowIfCancellationRequested();
        string html = Build(template, key, record).Html();
        if (html != Html()) throw new InvalidDataException("记录已变化，请重新载入后再导出。");
        token.ThrowIfCancellationRequested();
        ReportTemplate.WriteNew(path, Encoding.UTF8.GetBytes(html));
    }
}
