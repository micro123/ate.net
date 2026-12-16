using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static void ControlChecks(string root)
    {
        var plan = new PcsPlan { Category = "B1" };
        var sim = plan.SimulateMissing(10);
        Check(sim.Cases.Length == 42 && sim.Cases[0].Level == -100 && sim.Cases[^1].Level == 100 &&
            Simulate(root, sim.Create("FourQuadrants", [10])).Verdict == TestVerdict.Pass, "output sweep");
        Check(Math.Abs(plan.QBoundary(60) - 80) < 1e-8, "reference Q");
        var atZero = sim.Cases.Single(c => c.Level == 0 && c.Mode == "感性极限");
        var edge = Measured(plan, atZero, ("Pac", i => i < 3000 ? 20 : 0), ("Qac", i => i < 3000 ? 105 : 100));
        var changed = sim with { Cases = sim.Cases.Select(c => c == atZero ? edge : c).ToArray() };
        Check(State(changed, 10) == TestVerdict.Fail && Findings(changed, 10).Single(f => f.Verdict == TestVerdict.Fail).Value == 0,
            "use last minute and strict quadrant comparison");
        Check((plan with { ChargeLimitPercent = 110 }).Preset(10).Length == 44, "extended charging range");
        Reject(() => (plan with { DischargeLimitPercent = 105 }).Validate());
    }
}
