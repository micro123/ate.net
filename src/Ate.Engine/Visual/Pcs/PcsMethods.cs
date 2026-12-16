using SimpleSharp.TestEngine;

namespace Ate.Visual;

public sealed partial record PcsPlan
{
    public static string[] Channels(int number) => number switch
    {
        3 or 11 => ["Pac"],
        4 => ["Fault","Alarm","Trip","Run"],
        5 => ["Riso","Rlimit","Alarm","Run"],
        6 => ["Run","Pac","CmdRun","Pset"],
        7 => ["Vdc","Idc","Pdc","Vac","Iac","F","Pac","Battery","BmsLink","MonitorLink"],
        8 => ["FaultCount","Echarge","Edischarge"],
        9 => ["EventCount","StoredDays"],
        10 => ["Pac","Qac"],
        12 or 13 => ["F","Pac"],
        14 => ["Pac","Qac","Vac","PF"],
        15 => ["Vac","Iac","Run","Alarm","Trip"],
        16 => ["Vac","Pac"],
        17 => ["Vac","Vload","Iac","Sync"],
        18 or 19 => ["Iripple", "Vripple"],
        20 => ["Order", "Iharm"],
        21 => ["THD"],
        22 => ["Ioffset"],
        23 => ["Udev","Phase"],
        24 => ["Unbalance"],
        25 => ["Pst"],
        26 => ["Vac"],
        30 => ["Vac","Pac","Qac","Run","Alarm"],
        31 or 32 => ["F","Pac","Qac","Run","Alarm"],
        33 => ["Grid","Auto","Vac","Iac","Pac","Qac","Igrid","PL","QL","QC"],
        57 => ["F","InterV","FundV"],
        34 or 35 => ["Pdc", "Pac", "Paux"],
        36 => ["Noise", "Background"],
        56 => ["Uaux", "Pac", "Run"],
        _ => []
    };

    public PcsCase[] Preset(int number)
    {
        IEnumerable<PcsCase> cases = number switch
        {
            3 or 11 => ActiveCases(number),
            >= 4 and <= 9 => InformationCases(number),
            10 => OutputCases(),
            12 or 13 => FrequencyCases(number),
            14 => ReactiveCases(),
            15 or 16 or 17 => TransferCases(number),
            18 or 19 => new[] { MaxDcV, MinDcV, DcPoints[1] }
                .Select(v => new PcsCase("", number, "充电", v, 100, 120000, 200, [])),
            >= 20 and <= 24 or 26 or 57 => QualityCases(number),
            25 => FlickerCases(),
            27 or 28 or 29 => RideCases(number),
            30 or 31 or 32 => AdaptationCases(number),
            33 => IslandCases(),
            34 or 35 => PowerCases(number),
            36 => new[] { "放电", "充电" }.Select(mode => new PcsCase("", 36, mode, 0, 100, 4, 1, [])),
            56 => [AuxiliaryCase()],
            _ => []
        };
        return cases.Select((c, i) => c with { Id = $"T{number:00}-{i+1:00}" }).ToArray();
    }

    internal static bool Matches(PcsCase a, PcsCase b) =>
        a.Item == b.Item && a.Mode == b.Mode && a.DcV == b.DcV && a.Level == b.Level && a.Ride == b.Ride && a.Load == b.Load &&
        (a.Item is >= 4 and <= 9 or 21 or 23 || a.PeriodMs == b.PeriodMs) && a.Initial == b.Initial && a.TargetChannel == b.TargetChannel &&
        (a.Item == 3 ? a.Events.Length == 2 && a.Events[0].Target == b.Events[0].Target &&
            a.Events[1].Target == 0 && a.Events.All(e => e.RampMs == 0) &&
            a.Events[1].AtMs - a.Events[0].AtMs >= 120000 :
            (a.Item is >= 4 and <= 9 || a.DurationMs == b.DurationMs) && a.Events.SequenceEqual(b.Events));

    public PcsPlan AddPreset(int number)
    {
        var list = Cases.ToList();
        foreach (var c in Preset(number))
            if (!list.Any(x => Matches(x, c)))
                list.Add(c with { Id = FreeId(c.Id, list) });
        return this with { Cases = list.ToArray() };
    }

    internal static string FreeId(string id, IEnumerable<PcsCase> cases)
    {
        string next = id;
        for (int i = 2; cases.Any(c => string.Equals(c.Id, next, StringComparison.OrdinalIgnoreCase)); i++)
            next = id[..Math.Min(42, id.Length)] + "-" + i;
        return next;
    }

    public PcsPlan SimulateMissing(int number, CancellationToken token = default, Action<string>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        var plan = AddPreset(number);
        var preset = Preset(number);
        var rows = plan.Cases.ToArray();
        long count = rows.Where(c => c.Capture != null).Sum(c => (long)c.Capture!.Mapping.Length * c.Count);
        for (int i = 0; i < rows.Length; ++i)
        {
            var c = rows[i];
            if (c.Item != number || c.Capture != null || !preset.Any(p => Matches(c,p))) continue;
            token.ThrowIfCancellationRequested();
            progress?.Invoke(c.Id);
            if (count + (long)c.Count * RequiredChannels(c).Length > 48_000_000)
                throw new InvalidDataException("通道数据超过 4800 万个数值，请按项目分批仿真");
            var cap = Simulate(c);
            count += (long)c.Count * cap.Mapping.Length;
            rows[i] = c with { Capture = cap };
        }
        var simulated = plan with { Cases = rows };
        if (number == 33 && simulated.Preset(33).Any(p => !simulated.Cases.Any(c => Matches(c,p))))
            return simulated.SimulateMissing(33,token,progress);
        return simulated;
    }

    // Replace only complete, untouched sets from the old catalog. Leave hand-authored rows and point bindings alone.
    internal PcsPlan UpdatePresets(PcsPlan next)
    {
        next.Validate();
        var sets = new Dictionary<int,PcsCase[]>();
        foreach (var group in Cases.GroupBy(c => c.Item))
        {
            if (group.Any(c => c.Capture != null || c.Input != null || c.Rules.Length > 0)) continue;
            var old = Preset(group.Key);
            if (old.Length != group.Count() || group.Zip(old).Any(pair => !pair.First.Events.SequenceEqual(pair.Second.Events) ||
                pair.First with { Events = pair.Second.Events, Rules = pair.Second.Rules } != pair.Second)) continue;
            sets[group.Key] = next.Preset(group.Key);
        }
        var updated = new List<PcsCase>();
        foreach (var row in Cases)
        {
            if (!sets.TryGetValue(row.Item,out var replacement)) updated.Add(row);
            else if (replacement.Length > 0)
            {
                updated.AddRange(replacement);
                sets[row.Item] = [];
            }
        }
        return next with { Cases = updated.ToArray() };
    }

    internal PcsCapture Simulate(PcsCase c)
    {
        Dictionary<string,double[]> data = c.Item switch
        {
            3 or 11 => new() { ["Pac"] = Response(c, c.Item == 3 ? 1000 : 80) },
            >= 4 and <= 9 => InformationSignals(c),
            10 => OutputSignals(c),
            12 or 13 => FrequencySignals(c),
            14 => ReactiveSignals(c),
            15 or 16 or 17 => TransferSignals(c),
            >= 20 and <= 24 or 26 or 57 => QualitySignals(c),
            25 => new() { ["Pst"] = Samples(c, t => .1 + .01 * (t / c.PeriodMs)) },
            27 or 28 or 29 => RideSignals(c),
            30 or 31 or 32 => AdaptationSignals(c),
            33 => IslandSignals(c),
            18 or 19 => new()
            {
                ["Iripple"] = Samples(c, t => MaxDcA * (.01 + .002 * Math.Sin(t / 5000))),
                ["Vripple"] = Samples(c, t => c.DcV * (.006 + .002 * Math.Cos(t / 5000)))
            },
            34 or 35 => PowerSignals(c),
            36 => new() { ["Noise"] = [62, 64, 69, 67], ["Background"] = [58, 57, 56, 57] },
            56 => new() { ["Uaux"] = Samples(c, c.Setpoint), ["Run"] = Samples(c, _ => 1),
                ["Pac"] = Samples(c, t => t is >= 360000 and < 480000 ? -RatedKW : RatedKW) },
            _ => throw new InvalidDataException("此项目需导入记录或检查证据")
        };
        return PcsCapture.Pack(this, c, "仿真", "模拟时钟", 0,
            data.Keys.Select(k => new PcsMapping(k, k, PcsCapture.Channels[k])).ToArray(), data.Values.ToArray());
    }

    private static double[] Samples(PcsCase c, Func<double,double> sample) =>
        Enumerable.Range(0, c.Count).Select(i => sample(i * c.PeriodMs)).ToArray();

    private static PcsFinding Pending(string name, string reason) =>
        new(name, "复核工况与证据", TestVerdict.Indeterminate, Text: reason);

    private static PcsFinding External(string name, string reason) =>
        Pending(name, reason) with { Reviewable = true };

    private static PcsFinding Limit(string name, string rule, double value, string unit, bool passed) =>
        double.IsFinite(value) ? new(name, rule, passed ? TestVerdict.Pass : TestVerdict.Fail, value, unit)
            : Pending(name, "计算结果无效");

    private static PcsFinding Metric(string name, string formula, double value, string unit) =>
        double.IsFinite(value) ? new(name, formula, Value: value, Unit: unit) : Pending(name, "计算结果无效");

    internal PcsSeries? Record(List<PcsFinding> report, PcsCase target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var found = Cases.Where(c => Matches(c, target)).ToArray();
        if (found.Length != 1 || found[0].Capture is not { } capture)
        {
            report.Add(Pending($"{target.Id}  {target.Description}", found.Length > 1 ? "重复工况" : "缺少对应记录"));
            return null;
        }
        return capture.Unpack(found[0], token);
    }

    private void AnalyzeRecords(List<PcsFinding> report, PcsCase[] expected, CancellationToken token,
        Action<List<PcsFinding>,PcsSeries> analyze)
    {
        foreach (var target in expected)
        {
            try
            {
                if (Record(report, target, token) is not { } data) continue;
                var c = data.Condition;
                foreach (string key in RequiredChannels(c)) data.Channel(key);
                report.Add(new(c.Id + "  " + c.Description, c.Capture!.Clock, Text: c.Capture.Source));
                analyze(report, data);
            }
            catch (InvalidDataException e) { report.Add(Pending(target.Id, e.Message)); }
        }
    }

    // Only completed, comparable groups may contribute to an extremum.
    private void Group(List<PcsFinding> report, string name, PcsCase[] expected,
        Func<PcsSeries,double> read, Func<string,double,PcsFinding> summarize,CancellationToken token=default)
    {
        var values = new List<(string Id,double Value)>();
        var sources = new HashSet<string>();
        foreach (var target in expected)
        {
            try
            {
                if (Record(report, target, token) is not { } data) continue;
                var c = data.Condition;
                sources.Add(c.Capture!.Source);
                double value = read(data);
                if (!double.IsFinite(value)) throw new InvalidDataException("计算结果无效");
                values.Add((c.Id, value));
            }
            catch (InvalidDataException ex) { report.Add(Pending(target.Id, ex.Message)); }
        }
        if (sources.Count > 1) report.Add(Pending(name, "来源不一致，不能混合选取极值"));
        else if (values.Count == expected.Length && values.Count > 0)
        {
            var max = values.MaxBy(x => x.Value);
            report.Add(summarize($"{name} · {max.Id} · {sources.Single()}", max.Value));
        }
    }
}
