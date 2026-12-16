using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static void InformationChecks(string root)
    {
        var items = Enumerable.Range(4,6).ToArray();
        var p = items.Aggregate(new PcsPlan(), (plan,i) => plan.SimulateMissing(i));
        Check(p.Cases.Length == 19, "information case count");
        foreach (int i in items)
        {
            var rows = Findings(p,i);
            Check(rows.Any(r => r.Value.HasValue) && rows.Count(r => r.Verdict == TestVerdict.Indeterminate) == 1 &&
                rows.Last().Reviewable, "manual check for " + i + " " + string.Join(" ", rows.Select(r => r.Text)));
        }
        Check(Findings(p,4).Count(r => r.Name.EndsWith("恢复用时")) == 6 &&
             Findings(p,5).Count(r => r.Name.EndsWith("低阻至停机") && r.Value == 200) == 2 &&
             Findings(p,6).Single(r => r.Name.EndsWith("功率首次响应")).Value == 200 &&
             Findings(p,7).Single(r => r.Name.EndsWith("运行功率")).Value == 30, "reported event timing");
        var project = p.Create("Information",items);
        Check(Simulate(root,project) is { Verdict: TestVerdict.Indeterminate, State: TestRunState.Completed },
            "evidence required for communication functions");
        var retention = p.Cases.Single(c => c.Item == 9);
        Check(State(p with { Cases = [Measured(p,retention,("EventCount",_ => 5),("StoredDays",_ => 179))] },9) ==
            TestVerdict.Fail, "retention data below limit");
        var command = p.Cases.Single(c => c.Item == 6) with { Capture = null, PeriodMs = 25, DurationMs = 2000 };
        var missing = Measured(p, command, ("Run",_ => 1), ("CmdRun",_ => 1), ("Pac",_ => 10), ("Pset",_ => 20));
        Check(Findings(p with { Cases = [missing] },6).Any(r => r.Text.Contains("CmdRun") && !r.Reviewable),
            "missing start cannot be confirmed as an observed response");
        var latched = Measured(p,p.Cases[0], ("Fault",i => i is >= 10 and < 50 ? 1 : 0),
            ("Alarm",i => i < 12 ? 0 : 12), ("Trip",i => i < 13 ? 0 : 1), ("Run",_ => 0));
        Check(Findings(p with { Cases = [latched,..p.Cases[1..]] },4).Any(r => r.Text.Contains("复位") && !r.Reviewable),
            "latched fault requires a reset record");
    }
}
