using Ate.Components;
using Ate.Outputs;
using SimpleSharp.TestEngine;

namespace Ate.Visual;

// Convert at the compatibility boundary. No resampling or re-encoding of the original capture.
internal static class PcsTable
{
    internal static SignalRecord Record(PcsCase c)
    {
        var cap = c.Capture!;
        var timing = cap.Timing;
        return new(c.Id,cap.Source,cap.Clock,cap.SourceHash,cap.ConditionHash,c.Count,cap.StartMs,
            c.Ordinal ? null : c.PeriodMs,cap.Mapping.Select(m => new SignalColumn(m.Channel,PcsCapture.Channels[m.Channel],
                m.Source,m.Unit,m.Scale,m.Offset)).ToArray(),cap.Data,cap.Checksum,
            timing == null ? null : new(timing.Recipe,timing.Started,timing.Times,timing.Hash,timing.MaxErrorMs,c.Input!.TolerancePercent))
        {
            TimeColumn=cap.TimeColumn,TimeUnit=cap.TimeUnit
        };
    }

    internal static PcsCapture Capture(SignalRecord r,PcsCase c)
    {
        if (c.Count != r.Count || r.PeriodMs != (c.Ordinal ? null : c.PeriodMs) ||
            r.Timing != null && r.Timing.TolerancePercent != c.Input?.TolerancePercent ||
            r.Columns.Any(m => !PcsCapture.Channels.TryGetValue(m.Key,out string? unit) || unit != m.Unit))
            throw new InvalidDataException($"{c.Id} 工况时基、通道或点表与记录不符");
        return new(r.Source,r.Clock,r.Start,r.SourceHash,r.ConditionHash,
            r.Columns.Select(m => new PcsMapping(m.Original,m.Key,m.OriginalUnit,m.Scale,m.Offset)).ToArray(),r.Data,r.Digest)
        {
            TimeColumn=r.TimeColumn ?? "time_ms",TimeUnit=r.TimeUnit ?? (c.Ordinal ? "序号" : "ms"),
            Timing=r.Timing is { } t ? new(t.Recipe,t.Started,t.Times,t.Hash,t.MaxErrorMs) : null
        };
    }

    internal static string[] Channels(int n) => n switch
    {
        4 => [..PcsPlan.Channels(n),"Temp","Idc","Iac","Vdc"],
        27 => ["Vac","Vpos","Vneg","Id","Iq","Ineg","Pac","Run"],
        28 or 29 => ["Vac","Id","Iq","Pac","Run"],
        _ => PcsPlan.Channels(n)
    };

    private static OutputType Numeric(string unit) => OutputType.Basic(OutputKind.Number,unit);
    internal static OutputType Type(int number) => number == 34 ? EfficiencyLibrary.Cases :
        new("pcs","samples"+number,1,OutputKind.Table)
        {
            RowKey="caseId",StableRows=true,
            Fields=[new("caseId","工况",OutputType.Basic(OutputKind.Identifier)),
                new("mode","运行条件",OutputType.Basic(OutputKind.Text)),new("dcV","直流电压",Numeric("V")),
                new("level","档位",Numeric("%")),new("sampleCount","采样点",Numeric("count")),
                new("source","记录来源",OutputType.Basic(OutputKind.Text),Nullable:true),
                ..Channels(number).Select(key => new OutputField(key,key,
                    OutputType.Channel(PcsCapture.Channels[key],number is not (20 or 36 or 57)),Nullable:true))]
        };

    internal static RecordSet Build(PcsPlan plan,int number,string key)
    {
        if (number == 34) return EfficiencyLibrary.Import(plan,key,true);
        var cases = plan.Cases.Where(c => c.Item == number).ToArray();
        var type = Type(number);
        TestValue Row(PcsCase c)
        {
            var fields = new Dictionary<string,TestValue>
            {
                ["caseId"]=TestValue.String(c.Id), ["mode"]=TestValue.String(c.Mode),["dcV"]=TestValue.Numeric(c.DcV,"V"),
                ["level"]=TestValue.Numeric(c.Level,"%"),["sampleCount"]=TestValue.Numeric(c.Capture == null ? 0 : c.Count,"count"),
                ["source"]=c.Capture == null ? TestValue.Null : TestValue.String(c.Capture.Source)
            };
            foreach (var channel in type.VisibleFields.Where(f => f.Type.Trace))
                fields.Add(channel.Key,c.Capture?.Mapping.Any(m => m.Channel == channel.Key) == true
                    ? TestValue.String($"{key}/{c.Id}/{channel.Key}") : TestValue.Null);
            return TestValue.Record(fields);
        }
        var table = new RecordSet(key,PcsCatalog.Item(number).Title+" · "+plan.Category,type,
            TestValue.List(cases.Select(Row)),cases.Where(c => c.Capture != null).Select(Record).ToArray())
        {
            Scope=plan.ReviewScope(number)
        };
        return table with { BindingHash=table.Basis() };
    }
}
