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
        var reactive = plan.SimulateMissing(14);
        Check(reactive.Cases.Length == 8 && reactive.Cases.All(c => c.PeriodMs == 20) &&
            State(reactive, 14) == TestVerdict.Pass,
            "reactive control " + string.Join(" ", Findings(reactive, 14).Where(f => f.Verdict is TestVerdict.Indeterminate or TestVerdict.Fail).Take(4)));
        Check(plan.VoltageQ(plan.RatedV) == 0 && plan.VoltageQ(.91 * plan.RatedV) == 30 &&
            Math.Abs(plan.VoltageQ(1.05 * plan.RatedV) + 15) < 1e-9 && Math.Abs(plan.PowerFactorQ(-.8) + 37.5) < 1e-9,
            "piecewise Q and power factor");
        Reject(() => plan.PowerFactorQ(0));
        var declared = plan with { CapacitiveKvar = 55, InductiveKvar = 64 };
        Check(declared.Preset(14)[2].Events.Select(e => e.Target).SequenceEqual([-55d,64,0]), "actual Q capability");
        var freq = new PcsPlan { Category = "A2" }.SimulateMissing(12).SimulateMissing(13);
        var reg = freq.Regulation;
        Check(reg.Primary(49.98) == 0 && reg.Primary(48.6) == .2 && Math.Abs(reg.Primary(50.1)+.1) < 1e-9 &&
            reg.Inertia(50.6, .5) == -.08 && reg.Inertia(50.6, -.5) == 0, "deadband, clamp and sign");
        Check(Findings(freq, 12).Count(f => f.Name.EndsWith("功率目标")) == 32 &&
            Findings(freq, 13).Count(f => f.Name.EndsWith("变化率")) == 8, "measurement points");
        Check(Simulate(root, freq.Create("Frequency", [12,13])).Verdict == TestVerdict.Pass, "frequency response");
        Reject(() => (freq with { Regulation = reg with { RateWindowMs = 150 } }).Validate());
        Reject(() => (freq with { Regulation = reg with { DroopPercent = 1 } }).Validate());
    }
}
