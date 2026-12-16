using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static PcsFinding[] Findings(PcsPlan plan, int n) => plan.Calculate(PcsCatalog.Item(n), default);
    private static TestVerdict State(PcsPlan plan, int n) => PcsFinding.Overall(Findings(plan, n));

    private static PcsCase Measured(PcsPlan plan, PcsCase c, params (string Name, Func<int,double> Value)[] channels) =>
        c with { Capture = PcsCapture.Pack(plan, c, "文件回放", "shared", 0,
            channels.Select(ch => new PcsMapping(ch.Name, ch.Name, PcsCapture.Channels[ch.Name])).ToArray(),
            channels.Select(ch => Enumerable.Range(0, c.Count).Select(ch.Value).ToArray()).ToArray()) };

    private static void PowerChecks(string root)
    {
        var signals = new PcsPlan().SimulateMissing(18).SimulateMissing(19).SimulateMissing(36);
        Check(new[] { 18,19,36 }.All(n => State(signals, n) == TestVerdict.Pass), "ripple and noise");
        var meter = new PcsPlan().AddPreset(18);
        PcsPlan Ripple(double peak) => meter with { Cases = meter.Cases.Select(c =>
            Measured(meter, c, ("Iripple", i => c.DcV == 600 && i == 28 ? peak : 3))).ToArray() };
        Check(State(Ripple(6), 18) == TestVerdict.Pass && State(Ripple(6.01), 18) == TestVerdict.Fail &&
            State(Ripple(-1), 18) == TestVerdict.Indeterminate, "max ripple in all windows");
        var mic = new PcsPlan().AddPreset(36);
        PcsPlan Noise(double level, double background) => mic with { Cases = mic.Cases.Select(c =>
            Measured(mic, c, ("Noise", _ => level), ("Background", _ => background))).ToArray() };
        foreach (var (level, background, adjusted) in new[] { (72,68,70), (71,65,70), (70,59,70) })
            Check(Findings(Noise(level, background), 36).Last() is { Verdict: TestVerdict.Pass, Value: var v } && v == adjusted,
                "background correction");
        Check(State(Noise(72,60), 36) == TestVerdict.Indeterminate && State(Noise(62,59), 36) == TestVerdict.Indeterminate &&
            State(Noise(65.2,60), 36) == TestVerdict.Indeterminate, "hearing protection and unmatched background");
        var sim = new PcsPlan().SimulateMissing(34).SimulateMissing(35);
        Check(sim.Cases.Length == 15 && sim.Cases.All(c => c.Count == 3000), "efficiency/loss conditions");
        var result = Simulate(root, sim.Create("Power", [34,35]));
        var all = result.Steps.SelectMany(s => PcsFinding.Read(s.Outputs)).ToArray();
        Check(result.Verdict == TestVerdict.Pass && all.Length == 64, $"power end to end {result.Verdict} {all.Length}");
        var maxima = all.Where(f => f.Verdict == TestVerdict.Pass).ToArray();
        Check(maxima.Length == 4 && maxima.All(f => f.Name.Contains("仿真")) &&
            maxima.Zip(new[] { 97,97,.3,.6 }).All(pair => Math.Abs(pair.First.Value!.Value - pair.Second) < 1e-9), "four extrema");

        foreach (string category in PcsCatalog.Categories)
        {
            var plan = new PcsPlan { Category = category }.AddPreset(34);
            // A ratio of means equals 95%, the mean of instantaneous ratios does not.
            plan = plan with { Cases = plan.Cases.Select(c => c.Mode == "充电"
                ? Measured(plan, c, ("Pac", i => i % 2 == 0 ? 89 : 109), ("Pdc", _ => 95), ("Paux", _ => 1))
                : Measured(plan, c, ("Pdc", _ => 99), ("Pac", _ => 96), ("Paux", _ => 1))).ToArray() };
            var rows = Findings(plan, 34);
            Check(rows.Single(f => f.Name.StartsWith("最大充电")).Value == 95 &&
                (State(plan, 34) == (category is "B2" or "B3" ? TestVerdict.Pass : TestVerdict.Fail)), "limits " + category);
        }
        var cases = sim.Cases;
        var first = cases[0];
        foreach (var bad in new[] {
            first with { Capture = null }, first with { Capture = null, PeriodMs = 100 },
            Measured(sim, first, ("Pac", _ => 0), ("Pdc", _ => 99), ("Paux", _ => 0)),
            Measured(sim, first, ("Pac", _ => 100), ("Pdc", _ => 96)),
            Measured(sim, first, ("Pac", _ => 100), ("Pdc", _ => 96), ("Paux", _ => 0)) })
        {
            var plan = sim with { Cases = [bad, ..cases[1..]] };
            Check(State(plan, 34) == TestVerdict.Indeterminate && !Findings(plan, 34).Any(f => f.Name.StartsWith("最大充电") && f.Value != null),
                "incomplete or mixed series");
        }
        Check(State(sim with { Cases = [..cases, first with { Id = "extra", Capture = null }] }, 34)
            == TestVerdict.Indeterminate, "duplicate");
        Check(sim.SimulateMissing(34).Cases.SequenceEqual(cases), "simulation is non-destructive");
        Check(State(sim with { Cases = cases.Select(c => c.Mode == "充电"
            ? c with { Capture = c.Capture! with { Source = "文件回放" } } : c).ToArray() }, 34)
            == TestVerdict.Indeterminate, "mixed origins across modes");
    }
}
