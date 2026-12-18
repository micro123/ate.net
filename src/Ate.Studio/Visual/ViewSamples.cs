using Ate.Outputs;
using SimpleSharp.TestEngine;

namespace Ate;

// Design-only examples. No execution steps, project recordings or device services are involved.
internal static class ViewSamples
{
    internal static OutputFrame Build(IEnumerable<OutputPort> ports, string stations, bool abnormal) =>
        Build(ports, StationProfile.Legacy(stations), abnormal);

    internal static OutputFrame Build(IEnumerable<OutputPort> ports, IEnumerable<string> stations, bool abnormal)
    {
        var batch = Guid.NewGuid();
        var snapshots = new List<OutputSnapshot>();
        foreach (var station in stations)
        {
            var run = Guid.NewGuid();
            bool alert = abnormal || station == "D";
            var verdict = alert ? TestVerdict.Fail : TestVerdict.Pass;
            foreach (var p in ports)
            {
                var id = new OutputIdentity(batch,run,station,p.Instance,p.Output,Guid.NewGuid(),1);
                var type = p.Type.PublicType();
                var sources = new Dictionary<string,(OutputType Type,int Index)>();
                TestValue Build(OutputType t,int index)
                {
                    TestValue Num(double n) => TestValue.Numeric(n,t.Unit == "" ? null : t.Unit);
                    TestValue Record(int i) => TestValue.Record(t.VisibleFields.Select(f =>
                        KeyValuePair.Create(f.Key,Build(f.Type,i))));
                    switch (t.Kind)
                    {
                        case OutputKind.Progress: return TestValue.Record(new Dictionary<string,TestValue>
                        {
                            ["done"] = TestValue.Numeric(8), ["total"] = TestValue.Numeric(12)
                        });
                        case OutputKind.Measurement:
                            return alert ? OutputCell.Measure(null,t.Unit,TestVerdict.Indeterminate,"R02","仿真缺测") :
                                OutputCell.Measure(Normal(t),t.Unit,verdict,"R02");
                        case OutputKind.Table: return TestValue.List(Enumerable.Range(1,6).Select(Record));
                        case OutputKind.Record: return Record(index);
                        case OutputKind.List: return TestValue.List(Enumerable.Range(1,3).Select(i => Build(t.Element!,i)));
                        case OutputKind.Evidence: return TestValue.Record(new Dictionary<string,TestValue>
                        {
                            ["name"] = TestValue.String("仿真附件"), ["type"] = TestValue.String("波形"),
                            ["integrity"] = TestValue.String("示例"), ["source"] = TestValue.String("R02")
                        });
                        case OutputKind.Channel or OutputKind.Series:
                            string key = $"example-{sources.Count}";
                            sources.Add(key,(t,index));
                            return TestValue.String(key);
                        case OutputKind.Status: return TestValue.String("运行中");
                        case OutputKind.Text or OutputKind.Identifier:
                            return TestValue.String(p.Instance == OutputCatalog.Run && p.Output == "serial" ? $"SIM-{station}" : $"R{index:D2}");
                        case OutputKind.Choice: return TestValue.String(t.Choices![(index-1)%t.Choices.Length]);
                        case OutputKind.Verdict: return TestValue.String(verdict.ToString());
                        case OutputKind.Timestamp: return TestValue.String("2026-12-16T12:00:00.0000000+08:00");
                        case OutputKind.Boolean: return TestValue.Bool(index % 2 == 0);
                        default: return Num(t.Unit switch
                        {
                            "count" => 3000, "%" => 97.5, "V" => 5.01 - .01 * index, _ => 10 + index * .75
                        });
                    }
                }
                snapshots.Add(new(id,type,Build(type,1),verdict,read:(key,ct) =>
                {
                    var (t,index) = sources[key];
                    var count = t.TimeAxis ? 3000 : 12;
                    var samples = Enumerable.Range(0,count).Select(i => Normal(t) +
                        (t.TimeAxis ? .1 * Math.Sin((i+index)*.1) : .01 - .001 * i)).ToArray();
                    if (alert && t.Limits?.Low is double low)
                    {
                        samples[^2] = low - .006;
                        samples[^1] = low - .03;
                    }
                    LimitRange? rule = t.Limits is { Low:double a, High:double b } ? new(a,b) : null;
                    return new(key,p.Title,t.Unit,samples,limits:rule,
                        verdicts: samples.Select(v => rule is not { } r ? TestVerdict.NotEvaluated :
                            r.Compare(v) == ReadingState.Pass ? TestVerdict.Pass : TestVerdict.Fail).ToArray(),
                        start:t.TimeAxis ? 0 : 1,periodMs:t.TimeAxis ? 200 : null,token:ct);
                }));
            }
        }
        return new(batch,snapshots);
    }

    private static double Normal(OutputType type) => type.Limits switch
    {
        { Low:double lo,High:double hi } => lo / 2 + hi / 2,
        { Low:double min } => min + 2,
        { High:double max } => max - 2,
        _ => type.Unit switch { "%" => 97, "V" => 5, "kW" => 96, _ => 1 }
    };
}
