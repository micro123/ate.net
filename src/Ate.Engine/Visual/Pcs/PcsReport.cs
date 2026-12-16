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
    internal string Summary => $"共 {Chapters.Length} 项    合格 {Chapters.Count(i => i.Status == "合格")}    " +
        $"超限 {Chapters.Count(i => i.Status == "超限")}    待复核 {Chapters.Count(i => i.Status == "待复核")}    " +
        $"未执行或停用 {Chapters.Count(i => i.Executions == 0)}";

    internal static PcsReport? From(ArchivedRun record, List<ReportLine> rows, ReportTemplate template)
    {
        var run = record.Run;
        var source = record.Snapshot;
        if (source?.Pcs is not { } plan)
        {
            if (rows.Any(r => r.Node != null) || run.Inputs.ContainsKey("pcsMethod"))
                throw new InvalidDataException("缺少 PCS 工程快照");
            return null;
        }
        if (source.Digest() != PlanIdentity.Of(run).Digest) throw new InvalidDataException("PCS 工程快照已改变");
        var disabled = source.DisabledSteps();
        var inspections = source.Blocks.Where(b => b.Kind == BlockKind.Inspection).ToArray();
        var results = run.Steps.Where(s => s.Outputs.ContainsKey("findings")).ToArray();
        var clauses = new List<PcsChapter>();
        foreach (var group in inspections.GroupBy(b => PcsCatalog.Resolve(b).Number))
        {
            int number = group.Key;
            var ids = group.Select(b => b.Id).ToHashSet();
            var executed = results.Where(s => ids.Contains(s.Outputs["node"].Text!)).ToArray();
            string status = executed.Length == 0 ? ids.All(disabled.Contains) ? "停用" : "未执行" :
                executed.Any(s => s.Verdict == TestVerdict.Fail) ? "超限" :
                executed.All(s => s.Verdict == TestVerdict.Pass && s.State == TestStepState.Completed) ? "合格" : "待复核";
            clauses.Add(new(PcsCatalog.Item(number),status,executed.Length,
                rows.Where(r => r.Node != null && ids.Contains(r.Node)).ToArray(),
                plan.Cases.Where(c => c.Item == number).ToArray(), PcsCheck.For(number),plan.MeasurementsFor(number).ToArray()));
        }
        if (clauses.Sum(c => c.Rows.Length) != rows.Count(r => r.Node != null))
            throw new InvalidDataException("检测记录未关联到快照中的条款");
        var selected = clauses.Where(ch => ch.Status != "停用").Select(ch => ch.Item.Number);
        return new(plan, run.Inputs.GetValueOrDefault("pcsMethod")?.Text ?? "历史版本未记录",
            clauses.ToArray(),plan.LabIssues(selected).ToArray(),template.PcsSections ?? DefaultSections(),template.Plots ?? new());
    }
}
