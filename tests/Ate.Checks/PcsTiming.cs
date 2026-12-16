using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static void TimingChecks(string root)
    {
        var plan = new PcsPlan { Category = "A1" };
        var c = new PcsCase("T", 11, "测试", 0, 100, 220, 20, []);
        PcsSeries Wave(double[] data) => new(c, new Dictionary<string,double[]> { ["Pac"] = data });
        var rising = Wave([10,10,10,82,91,101,104,99,99,100,100]);
        var falling = Wave([100,100,100,0,-80,-100,-98,-101,-100,-100,-100]);
        var a = rising.Step("Pac", 40, 220, 100, 100, 40);
        var b = falling.Step("Pac", 40, 220, -100, 100, 60);
        Check(a is { Start: 10, ResponseMs: 40, SettledMs: 100, Mean: 100, ErrorPercent: 0 } &&
            b is { Start: 100, ResponseMs: 40, SettledMs: 100, Mean: -100, ErrorPercent: 0 }, "first versus stable " + a + " " + b);
        Check(rising.Step("Pac", 40, 140, 100, 100, 20).SettledMs == null &&
            falling.Step("Pac", 40, 80, -100, 100, 20).ResponseMs == null, "no false crossings");
        Reject(() => rising.Step("Pac", 0, 220, 100, 100, 20));
        Reject(() => rising.Step("Pac", 40, 220, 10, 100, 20));
        var sim = plan.SimulateMissing(3).SimulateMissing(11);
        Check(State(sim, 3) == TestVerdict.Pass && Findings(sim, 3).Count(f => f.Value == 1000) == 4, "start and stop");
        Check(Simulate(root, sim.Create("Active", [3,11])).Verdict == TestVerdict.Pass &&
            Findings(sim, 11).Count(f => f.Value == 80) >= 20, "active power steps");
        Check(State(new PcsPlan().SimulateMissing(11), 11) == TestVerdict.Indeterminate, "advice is not mandatory");
        var start = plan.Preset(3)[0];
        var shortHold = Measured(plan, start, ("Pac", i => i <= 300 || i >= 630 ? 0 : 100));
        var partial = sim with { Cases = [shortHold, ..sim.Cases[1..]] };
        Check(State(partial, 3) == TestVerdict.Indeterminate, "insufficient hold");
        var power = plan.Preset(11);
        var failed = plan with { Cases = power.Select(p =>
            Measured(plan, p, ("Pac", i => p.Setpoint(i * 20 - 320)))).ToArray() };
        Check(State(failed, 11) == TestVerdict.Fail, "slow step");
    }
}
