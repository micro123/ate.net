using SimpleSharp.TestEngine;

namespace Ate.Visual;

internal sealed record PcsChapter(PcsItem Item, string Status, int Executions, ReportLine[] Rows,
    PcsCase[] Cases, PcsCheck[] Checks, PcsMeasurement[] Measurements)
{
    internal string Sources => string.Join("、", Cases.Where(c => c.Capture != null)
        .Select(c => c.Capture!.Source).Distinct().Concat(Measurements.Length == 0 ? [] : new[] { "专项报告" }));
    internal string Coverage => $"{Cases.Count(c => c.Capture != null)} / {Cases.Length}";
    internal string Heading => $"{Item.Number:00}  {Item.Title}";
}

public sealed record PcsPlots(bool AllCases = false, string Channel = "");

internal sealed partial record PcsReport(PcsPlan Plan, string Version, PcsChapter[] Chapters, string[] Issues, ReportField[] Layout,
    PcsPlots Plots)
{
    internal static readonly IReadOnlyDictionary<string,string> Sections = new Dictionary<string,string>
    {
        ["lab"]="试验条件", ["instruments"]="仪器与校准", ["cases"]="工况与记录", ["mapping"]="通道映射",
        ["events"]="指令与时序", ["rules"]="自定义判据", ["charts"]="记录曲线", ["checks"]="检查与证据"
    };
    internal static ReportField[] DefaultSections() => Sections.Keys.Select(k => new ReportField(k,true)).ToArray();
    internal const string Calculation = "PCS-2023.2";
    internal string Summary => SummaryOf(Chapters.Select(c => c.Status).ToArray());
    private static string SummaryOf(string[] statuses) =>
        $"共 {statuses.Length} 项    合格 {statuses.Count(s => s == "合格")}    " +
        $"超限 {statuses.Count(s => s == "超限")}    待复核 {statuses.Count(s => s == "待复核")}    " +
        $"未执行或停用 {statuses.Count(s => s is "未执行" or "停用")}";

    internal static string RunSummary(VisualProject source, TestRunResult run)
    {
        string verdict = run.Verdict switch { TestVerdict.Pass => "合格",TestVerdict.Fail => "超限",_ => "待复核" };
        var statuses = GroupResults(source,run).Select(c => c.Status).ToArray();
        return $"复算完成 · {verdict}" + (statuses.Length == 0 ? "" : "    " + SummaryOf(statuses));
    }

    internal static PcsReport? From(ArchivedRun record, List<ReportLine> rows, ReportTemplate template)
    {
        var run = record.Run;
        var source = record.Snapshot;
        if (source?.InspectionPlan() is not { } plan)
        {
            if (rows.Any(r => r.Node != null) || run.Inputs.ContainsKey("pcsMethod") || run.Inputs.ContainsKey("inspectionMethod"))
                throw new InvalidDataException("缺少 PCS 工程快照");
            return null;
        }
        if (source.Digest() != PlanIdentity.Of(run).Digest) throw new InvalidDataException("PCS 工程快照已改变");
        var clauses = new List<PcsChapter>();
        foreach (var (number,ids,status,executions) in GroupResults(source,run))
        {
            clauses.Add(new(PcsCatalog.Item(number),status,executions,
                rows.Where(r => r.Node != null && ids.Contains(r.Node)).ToArray(),
                plan.Cases.Where(c => c.Item == number).ToArray(), PcsCheck.For(number),plan.MeasurementsFor(number).ToArray()));
        }
        if (clauses.Sum(c => c.Rows.Length) != rows.Count(r => r.Node != null))
            throw new InvalidDataException("检测记录未关联到快照中的条款");
        var selected = clauses.Where(ch => ch.Status != "停用").Select(ch => ch.Item.Number);
        var method = run.Inputs.GetValueOrDefault(source.Inspections == null ? "pcsMethod" : "inspectionMethod")?.Text;
        if (source.Inspections is { } inspections && method != inspections.Library(source).Content.Catalog!.Calculation)
            throw new InvalidDataException("报告计算版与方案不一致");
        return new(plan, method ?? "历史版本未记录",
            clauses.ToArray(),plan.LabIssues(selected).ToArray(),template.PcsSections ?? DefaultSections(),template.Plots ?? new());
    }

    private static IEnumerable<(int Number, HashSet<string> Ids, string Status, int Executions)> GroupResults(
        VisualProject source, TestRunResult run)
    {
        var disabled = source.DisabledSteps();
        var inspections = source.Blocks.Where(b => b.IsPcsItem()).ToArray();
        var results = run.Steps.Where(s => s.Outputs.ContainsKey("findings") || s.Outputs.ContainsKey("basis")).ToArray();
        foreach (var group in inspections.GroupBy(b => PcsCatalog.Resolve(b).Number))
        {
            int number = group.Key;
            var ids = group.Select(b => b.Id).ToHashSet();
            var executed = results.Where(s => ids.Contains(s.Outputs["node"].Text!)).ToArray();
            string status = executed.Length == 0 ? ids.All(disabled.Contains) ? "停用" : "未执行" :
                executed.Any(s => s.Verdict == TestVerdict.Fail) ? "超限" :
                executed.All(s => s.Verdict == TestVerdict.Pass && s.State == TestStepState.Completed) ? "合格" : "待复核";
            yield return (number,ids,status,executed.Length);
        }
    }
}
