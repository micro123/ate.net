using SimpleSharp.TestEngine;

namespace Ate.Components;

public sealed record ClauseSummary(string Library,string Clause,string Title,int Executions,TestVerdict Verdict,int Reviews)
{
    public string Status => Verdict switch { TestVerdict.Pass=>"合格",TestVerdict.Fail=>"超限",_=>"待复核" };
    public static ClauseSummary[] Read(TestRunResult run) => run.Steps
        .Where(s => s.State == TestStepState.Completed && s.Outputs.GetValueOrDefault("clause")?.Text is { Length:>0 })
        .GroupBy(s => (Library:s.Outputs["library"].Text!,Clause:s.Outputs["clause"].Text!))
        .Select(g => new ClauseSummary(g.Key.Library,g.Key.Clause,g.First().Outputs["component"].Text!,g.Count(),
            ComponentResult.Overall(g.Select(s => s.Verdict)),g.Count(s => s.Verdict == TestVerdict.Indeterminate ||
                ComponentLine.Read(s.Outputs).Any(l => l.Verdict == TestVerdict.Indeterminate)))).ToArray();

    public static string Summary(ClauseSummary[] clauses) =>
        $"共 {clauses.Length} 项    合格 {clauses.Count(s => s.Verdict == TestVerdict.Pass)}    " +
        $"超限 {clauses.Count(s => s.Verdict == TestVerdict.Fail)}    待复核 {clauses.Count(s => s.Reviews > 0)}    " +
        $"执行 {clauses.Sum(s => s.Executions)} 次";
}
