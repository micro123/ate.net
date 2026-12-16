using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static void RideChecks(string root)
    {
        var plan = new PcsPlan { Category = "A1" };
        Check(plan.RideDuration(0) == 150 && plan.RideDuration(.2) == 625 && plan.RideDuration(.9) == 2000 &&
            plan.RideDuration(1.3) == 500 && plan.RideDuration(1.25) == 1000 && plan.RideDuration(1.2) == 10000 &&
            new PcsPlan().RideDuration(.85) == 2000, "ride-through profiles");
        Check(plan.Preset(27).Length == 170 && plan.Preset(28).Length == 99 && plan.Preset(29).Length == 30, "type matrix");
        var all = plan.SimulateMissing(27);
        all.Validate();
        var low = Findings(all, 27);
        Check(low.Length < 1024 && low.All(f => f.Verdict != TestVerdict.Fail) &&
            low.Count(f => f.Rule.Contains("响应 / 调节")) > 160, "LVRT " + string.Join(" ",low.Where(f => f.Verdict == TestVerdict.Fail).Take(2)));
        Check(State(all with { Cases = all.Cases[1..] }, 27) == TestVerdict.Indeterminate, "missing no-load baseline");
        var continuous = plan.SimulateMissing(29);
        Check(Simulate(root, continuous.Create("Ride", [29])).Verdict == TestVerdict.Pass, "continuous low/high faults");
        var b2 = new PcsPlan().SimulateMissing(28);
        Check(b2.Cases.Length == 51 && State(b2, 28) == TestVerdict.Pass, "B2 HVRT");
        PcsPlan Distort(int n, string key, int index, double value)
        {
            var c = b2.Cases[n];
            var cap = c.Capture!;
            var data = cap.Unpack(c);
            data.Channel(key)[index] = value;
            var altered = c with { Capture = PcsCapture.Pack(b2, c, "仿真", cap.Clock, 0, cap.Mapping, data.Columns.Values.ToArray()) };
            return b2 with { Cases = b2.Cases.Select(t => t == c ? altered : t).ToArray() };
        }
        Check(State(Distort(1, "Run", 3030, 0), 28) == TestVerdict.Fail, "disconnected under load");
        var bad = Findings(Distort(0, "Vac", 3060, 380), 28);
        Check(bad.Count(f => f.Text.Contains("空载曲线")) == 16, "invalid no-load profile blocks all repeated conditions");
        Reject(() => (plan with { FaultGapMs = 100 }).Validate());
        var voltage = new PcsPlan { Category = "B3" }.SimulateMissing(30);
        Check(voltage.Cases.Length == 34 && State(voltage, 30) == TestVerdict.Pass &&
            Findings(voltage, 30).Count(f => f.Name.EndsWith("停机") && f.Value == 100) == 10, "B3 operation regions");
        var freq = plan.SimulateMissing(31).SimulateMissing(32);
        Check(freq.Cases.Length == 26 && State(freq, 31) == TestVerdict.Indeterminate &&
            Findings(freq, 31).Count(f => f.Name.EndsWith("反向") && f.Value == 100) == 6, "frequency zones");
        Check(State(freq, 32) == TestVerdict.Pass && Findings(freq, 32).Count(f => f.Rule.Contains("超过 2")) == 2, "500 ms rate limit");
    }
}
