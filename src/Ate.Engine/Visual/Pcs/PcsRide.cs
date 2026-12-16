namespace Ate.Visual;

public sealed record PcsRide(string Fault, double Gain, int Repeat);

public sealed partial record PcsPlan
{
    public static readonly string[] UnbalancedFaults = ["A 接地","B 接地","C 接地","AB 相间","BC 相间","CA 相间","AB 接地","BC 接地","CA 接地"];
    public string UnbalancedFault { get; init; } = "AB 相间";
    public int FaultGapMs { get; init; } = 500;
    public double IqCapacityPercent { get; init; } = 105;
    public double HighRideDcV { get; init; }
    private double LowBoundary => Category is "A1" or "A2" ? .90 : .85;
    private bool Support => Category is "A1" or "A2" or "B1";

    internal int RideDuration(double u) => u switch
    {
        >= 1.25 + 1e-10 => 500, >= 1.20 + 1e-10 => 1000, > 1 => 10000,
        < .2 => 150, _ => (int)Math.Ceiling(625 + 1375 * (u-.2) / (LowBoundary-.2) - 1e-9)
    };

    private IEnumerable<(string Fault, PcsEvent[] Profile)> RideProfiles(int item)
    {
        PcsEvent[] Make(double[] sequence, int gap = 0)
        {
            var events = new List<PcsEvent>();
            int at = 3000;
            for (int i = 0; i < sequence.Length; i++)
            {
                if (i > 0 && gap != 0) { events.Add(new(at, RatedV)); at += gap; }
                events.Add(new(at, sequence[i]*RatedV));
                at += RideDuration(sequence[i]);
            }
            events.Add(new(at, RatedV));
            return events.ToArray();
        }
        if (item == 27)
            foreach (var u in new[] { 0,.2,.4,.6,.8 })
            {
                yield return ("三相", Make([u]));
                yield return (UnbalancedFault, Make([u]));
            }
        else if (item == 28)
            foreach (var u in new[] { 1.15,1.22,1.30 }) yield return ("三相", Make([u]));
        else
        {
            foreach (var (a,b) in new[] { (0d,0d), (0,.2), (.4,.6), (.4,.8) })
                yield return ("低低", Make([a,b], FaultGapMs));
            foreach (var (a,b) in new[] { (0d,1.30), (.2,1.20) })
                yield return ("低高", Make([a,b,a,b,a,b]));
        }
    }

    private IEnumerable<PcsCase> RideCases(int n)
    {
        foreach (var (fault, events) in RideProfiles(n))
        {
            string profile = string.Join("/", events.Where(e => e.Target != RatedV).Take(2).Select(e => $"{100*e.Target/RatedV:F0}"));
            PcsCase Row(double level, double dc, double k, int repeat)
            {
                string mode = level == 0 ? "空载" : level > 0 ? "放电" : "充电";
                string gain = k == 0 ? "" : FormattableString.Invariant($" K{k:G}");
                return new("", n, $"{mode} {fault} {profile}%{gain}" + (repeat > 1 ? " 复测" : ""),
                    dc, level, events[^1].AtMs+6000, 1, events)
                    { TargetChannel = "Vac", Initial = RatedV, Ride = new(fault, k, repeat) };
            }
            yield return Row(0,0,0,0);
            double[] gains = n == 29 ? [2] : !Support ? [0] : [fault == "三相" ? 1.5 : 1, 3];
            double[] dcValues = n == 28 ? [HighRideDcV > 0 ? HighRideDcV : MinDcV, MaxDcV] : [0];
            foreach (double dc in dcValues)
                foreach (double level in new[] { Regulation.LowPercent, Regulation.HighPercent, -Regulation.LowPercent, -Regulation.HighPercent })
                    foreach (double k in gains)
                        for (int repeat = 1; repeat <= (n == 29 ? 1 : 2); repeat++)
                            yield return Row(level,dc,k,repeat);
        }
    }

    public string[] RequiredChannels(PcsCase c)
    {
        if (c.Item == 4 && ActionChannel(c.Mode) is { } action) return [..Channels(4),action];
        if (c.Item is 27 or 28 or 29)
        {
            if (c.Level == 0) return ["Vac"];
            if (!Support) return ["Vac","Id","Pac","Run"];
            if (c.Item == 27 && c.Ride?.Fault != "三相")
                return ["Vac","Vpos","Vneg","Id","Iq","Ineg","Pac","Run"];
            return ["Vac","Id","Iq","Pac","Run"];
        }
        if (c.Item == 17 && c.Mode != "恢复并网") return ["Vac","Vload","Iac"];
        if (c.Item == 23 && c.Mode != "离网") return ["Udev"];
        return Channels(c.Item);
    }

    private double DeltaIq(double u, double gain)
    {
        double raw = gain * (u < LowBoundary ? LowBoundary-u : u > 1.1 ? 1.1-u : 0);
        double capacity = IqCapacityPercent / 100;
        return Math.Clamp(raw, -capacity, capacity) * RatedA;
    }

    private Dictionary<string,double[]> RideSignals(PcsCase c)
    {
        var values = new Dictionary<string,double[]> { ["Vac"] = Samples(c, c.Setpoint) };
        if (c.Level == 0) return values;
        double p = c.Level * RatedKW / 100;
        double Voltage(double at) => c.Setpoint(at) / RatedV;
        bool asym = c.Item == 27 && c.Ride!.Fault != "三相";
        double Positive(double at) => asym ? (2 + Voltage(at))/3 : Voltage(at);
        double Negative(double at) => (1-Voltage(at))/3;
        values["Pac"] = Samples(c, t => Voltage(t) < 1 ? 0 : p);
        values["Id"] = Samples(c, t => Voltage(t) < 1 ? 0 : RatedA * c.Level / 100);
        values["Run"] = Samples(c, _ => 1);
        if (Support)
        {
            double k = c.Ride!.Gain;
            values["Iq"] = Samples(c, t => DeltaIq(Positive(t-15), k));
            if (asym)
            {
                values["Vpos"] = Samples(c, t => RatedV * Positive(t));
                values["Vneg"] = Samples(c, t => RatedV * Negative(t));
                values["Ineg"] = Samples(c, t => k * Negative(t-15) * RatedA);
            }
        }
        return values;
    }
}
