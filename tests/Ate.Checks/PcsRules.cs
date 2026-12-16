using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class VisualChecks
{
    private static void RuleChecks(string root)
    {
        var plan = new PcsPlan();
        var raw = new PcsCase("C", 8, "实测", 0, 0, 1000, 100, [new(200, 5), new(500, 2)]);
        double[] values = [0,1,5,5,6,2,1,2,2,2];
        var c = Measured(plan, raw, ("Pac", i => values[i]));
        var data = c.Capture!.Unpack(c);
        PcsRule Rule(PcsStatistic s) => new(s.ToString(), "Pac", s, 0, 1000, High: 1000, Reference: 2);
        var rules = Enum.GetValues<PcsStatistic>().Select(s => s switch
        {
            PcsStatistic.Envelope => Rule(s) with { High = null, Bounds = [new(0,0,2), new(500,0,6), new(1000,0,6)] },
            PcsStatistic.MovingMean or PcsStatistic.MovingRms => Rule(s) with { Reference = 200 },
            _ => Rule(s)
        }).ToArray();
        double[] expected = [2.6,0,6,6,6,Math.Sqrt(10.4),Math.Sqrt(10.4-2.6*2.6),6,2/.9,2.6,200,0,700,300,1,1.4,5.5,Math.Sqrt(30.5)];
        foreach (var pair in rules.Zip(expected))
        {
            pair.First.Validate(c);
            var value = pair.First.Evaluate(data, default).Value;
            Check(value.HasValue && Math.Abs(value.Value - pair.Second) < 1e-8, $"{pair.First.Label} got {value} expected {pair.Second}");
        }
        var custom = plan with { Cases = [c with { Rules = rules }] };
        Check(Simulate(root, custom.Create("Rule", [8])).Verdict == TestVerdict.Fail, "envelope failure");
        var ok = custom with { Cases = [c with { Rules = [rules[0]] }] };
        Check(State(ok, 8) == TestVerdict.Indeterminate && Findings(ok, 8).Last().Verdict == TestVerdict.Pass,
            "user criterion cannot clear missing standard evidence");
        var missed = Rule(PcsStatistic.Above) with { Reference = 7 };
        Check(missed.Evaluate(data, default).Verdict == TestVerdict.Indeterminate, "missing crossing");
        Reject(() => (Rule(PcsStatistic.Envelope) with { Bounds = [new(0,1,0)] }).Validate(c));
        Reject(() => (Rule(PcsStatistic.MovingRms) with { Reference = 210 }).Validate(c));
        Reject(() => (Rule(PcsStatistic.Mean) with { Low = 2000 }).Validate(c));
        Reject(() => (c with { Rules = [missed, missed] }).Validate(plan));
    }
}
