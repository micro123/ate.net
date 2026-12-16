using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static void QualityChecks(string root)
    {
        var island = new PcsPlan { Mode = "离网型" };
        var quality = island.SimulateMissing(21).SimulateMissing(23).SimulateMissing(24).SimulateMissing(26);
        Check(Simulate(root, quality.Create("Quality", [21,23,24,26])).Verdict == TestVerdict.Pass, "island quality");
        var phase = island.AddPreset(23);
        var bad = phase with { Cases = phase.Cases.Select(c =>
            Measured(phase, c, ("Udev", _ => 5), ("Phase", _ => -3))).ToArray() };
        Check(Findings(bad, 23).Count(f => f.Verdict == TestVerdict.Fail) == 2 &&
            Findings(bad, 23).Count(f => f.Verdict == TestVerdict.Pass) == 2, "strict phase vs inclusive voltage");
        var c = island.Preset(26).Single();
        PcsPlan Spike(int index) => island with { Cases = [Measured(island, c, ("Vac", i => i == index ? 456 : 380))] };
        Check(State(Spike(54), 26) == TestVerdict.Pass && State(Spike(55), 26) == TestVerdict.Fail, "100 ms boundary");
        var unbalance = island.Preset(24);
        PcsPlan Tail(int n) => island with { Cases = unbalance.Select(t =>
            Measured(island, t, ("Unbalance", i => i < n ? 4 : 1))).ToArray() };
        Check(State(Tail(10), 24) == TestVerdict.Pass && State(Tail(11), 24) == TestVerdict.Fail, "P95 nearest rank");
        var grid = new PcsPlan { Mode = "并网型" }.SimulateMissing(20).SimulateMissing(22).SimulateMissing(57);
        Check(State(grid, 22) == TestVerdict.Pass && State(grid, 57) == TestVerdict.Indeterminate, "grid requirements");
        Check(Simulate(root, grid.Create("Harmonics", [20])).Verdict == TestVerdict.Pass &&
            Findings(grid, 20).Count(f => f.Verdict == TestVerdict.Pass) == 300, "harmonic order and total");
        Check(PcsPlan.HarmonicLimit(2) == 1 && PcsPlan.HarmonicLimit(9) == 4 && PcsPlan.HarmonicLimit(18) == .375 &&
            PcsPlan.HarmonicLimit(36) == .075 && PcsPlan.HarmonicLimit(49) == .3, "table 1 bands");
        Check(!Signals.Sources(grid.Create("Spectrum", [20])).Any(x => x.Key.StartsWith("T20")), "no spectrum as time axis");
        var sweep = grid.Cases[0];
        var file = Path.Combine(root, "spectrum.csv");
        PcsCsv.Export(file, sweep);
        Check(PcsCsv.Columns(file).First() == "index" &&
            PcsCsv.Import(grid, sweep, file, "index", "序号", "analyzer", sweep.Capture!.Mapping)
                is { TimeUnit: "序号", Checksum: var sum } && sum == sweep.Capture.Checksum, "ordinal CSV");
        File.Delete(file);
        var flicker = new PcsPlan().SimulateMissing(25);
        Check(Findings(flicker, 25).Count(f => f.Name.Contains("Plt")) == 6 &&
            Findings(flicker, 25).Count(f => f.Name.Contains("Pst")) == 72 &&
            State(flicker, 25) == TestVerdict.Indeterminate, "flicker summary and external limit");
        Check(Math.Abs(PcsPlan.LongFlicker([1,1,1,1,1,1,2,2,2,2,2,2])-Math.Cbrt(4.5)) < 1e-9, "cubic aggregation");
        Reject(() => PcsPlan.LongFlicker([1,2]));
        Reject(() => PcsPlan.LongFlicker([-1,1,1,1,1,1,2,2,2,2,2,2]));
    }
}
