using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Ate.Outputs;
using SimpleSharp.TestEngine;

namespace Ate.Components;

public sealed record SignalColumn(string Key,string Unit,string Original,string OriginalUnit,double Scale,double Offset);
public sealed record RecordedTime(string Recipe,DateTimeOffset Started,byte[] Times,string Hash,
    double MaxErrorMs,double TolerancePercent);

// Source bytes and their time basis remain part of the project. Components pass only typed references.
public sealed record SignalRecord(string Row,string Source,string Clock,string SourceHash,string ConditionHash,
    int Count,double Start,double? PeriodMs,SignalColumn[] Columns,byte[] Data,string Digest,RecordedTime? Timing = null)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? TimeColumn { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? TimeUnit { get; init; }
    internal static bool Hash(string? text) => text is { Length:64 } && text.All(char.IsAsciiHexDigit);

    internal void Check()
    {
        if (!OutputType.Id(Row) || !LibraryFile.Caption(Source) || !LibraryFile.Caption(Clock) ||
            !Hash(SourceHash) || !Hash(ConditionHash) || Count is <1 or >2_000_000 || !double.IsFinite(Start) ||
            PeriodMs is double p && (!double.IsFinite(p) || p <= 0 || !double.IsFinite(Start + Count*p)) ||
            Columns is not { Length: >=1 and <=48 } || Columns.Any(c => c == null || !OutputType.Id(c.Key) ||
                c.Unit == null || c.Unit.Length > 64 || string.IsNullOrWhiteSpace(c.Original) || c.Original.Length > 96 ||
                c.OriginalUnit == null || c.OriginalUnit.Length > 64 || !double.IsFinite(c.Scale) || c.Scale == 0 ||
                !double.IsFinite(c.Offset)) || Columns.DistinctBy(c => c.Key).Count() != Columns.Length ||
            (long)Count*Columns.Length > 4_000_000 || Data is not { Length:>0 } ||
            Digest != Convert.ToHexString(SHA256.HashData(Data)))
            throw new InvalidDataException($"{Row} 记录时基、通道、规模或摘要无效");
        if (Timing is { } t && (PeriodMs == null || !Hash(t.Recipe) || t.Times is not { Length:>0 } ||
            t.Hash != Convert.ToHexString(SHA256.HashData(t.Times)) || !double.IsFinite(t.MaxErrorMs) || t.MaxErrorMs < 0 ||
            !double.IsFinite(t.TolerancePercent) || t.TolerancePercent is <0 or >100))
            throw new InvalidDataException(Row + " 原始时间或点表信息无效");
    }

    private void Decode(byte[] bytes,int width,Action<int,int,double> accept,CancellationToken token)
    {
        using var source = new ZLibStream(new MemoryStream(bytes,false),CompressionMode.Decompress);
        Span<byte> buffer = stackalloc byte[8192];
        try
        {
            for (int column=0;column<width;column++)
                for (int i=0;i<Count;i+=1024)
                {
                    token.ThrowIfCancellationRequested();
                    int size = Math.Min(1024,Count-i);
                    source.ReadExactly(buffer[..(size*sizeof(double))]);
                    for (int j=0;j<size;j++)
                    {
                        double value = BinaryPrimitives.ReadDoubleLittleEndian(buffer[(j*sizeof(double))..]);
                        if (!double.IsFinite(value)) throw new InvalidDataException(Row + " 记录含非有限值");
                        accept(column,i+j,value);
                    }
                }
            if (source.ReadByte() != -1) throw new InvalidDataException(Row + " 记录超出预定长度");
        }
        catch (EndOfStreamException e) { throw new InvalidDataException(Row+" 记录不完整",e); }
    }

    private double[]? Times(bool materialize,CancellationToken token)
    {
        if (Timing == null) return null;
        var values = materialize ? new double[Count] : null;
        double previous = double.NegativeInfinity, maximum = 0;
        double period = PeriodMs!.Value;
        Decode(Timing.Times,1,(_,i,time) =>
        {
            double error = Math.Abs((time-Start)-i*period);
            if (time <= previous || i == 0 && time != Start || error > period*Timing.TolerancePercent/100 + 1e-7)
                throw new InvalidDataException($"{Row} 第 {i+1} 个时间戳无效");
            maximum = Math.Max(maximum,error);
            previous = time;
            if (values != null) values[i]=time;
        },token);
        if (maximum != Timing.MaxErrorMs) throw new InvalidDataException(Row + " 原始时基偏差已变化");
        return values;
    }

    internal void Verify(CancellationToken token)
    {
        Times(false,token);
        Decode(Data,Columns.Length,static (_,_,_) => { },token);
    }

    internal MeasurementSeries Read(string reference,string key,CancellationToken token,TestStepResult? step)
    {
        int index = Array.FindIndex(Columns,c => c.Key == key);
        if (index < 0) throw new InvalidDataException($"{Row} 缺少通道 {key}");
        var samples = new double[Count];
        Decode(Data,Columns.Length,(column,i,v) => { if (column == index) samples[i]=v; },token);
        return new(reference,key,Columns[index].Unit,samples,step?.Outputs["node"].Text ?? "",
            steps:step == null ? null : [step],start:Start,periodMs:PeriodMs,times:Times(true,token),token:token);
    }

    // Analysis windows are half-open relative to the first timestamp. Never replace an irregular time axis.
    internal Dictionary<string,double> Means(IEnumerable<WindowMean> windows,CancellationToken token)
    {
        if (PeriodMs is not double period) throw new InvalidDataException($"{Row} 序号记录不支持时间窗");
        var times = Times(true,token);
        var columns = windows.Select(w =>
        {
            if (w.ToMs > period*Count + 1e-7) throw new InvalidDataException($"{Row} 窗口超出采集范围");
            return new MeanAccumulator(w,Array.FindIndex(Columns,c => c.Key == w.Channel));
        }).ToArray();
        var byChannel = columns.ToLookup(a => a.Index);
        Decode(Data,Columns.Length,(column,i,value) =>
        {
            double at = times == null ? i*period : times[i]-Start;
            foreach (var metric in byChannel[column])
                if (at >= metric.Window.FromMs && at < metric.Window.ToMs) metric.Add(value);
        },token);
        return columns.Where(c => c.Count != 0 && double.IsFinite(c.Sum)).ToDictionary(c => c.Window.Key,c => c.Sum/c.Count);
    }

    private sealed class MeanAccumulator(WindowMean window,int index)
    {
        internal readonly WindowMean Window = window;
        internal readonly int Index = index;
        internal int Count;
        internal double Sum;
        private double _correction;
        internal void Add(double value)
        {
            double delta = value - _correction, next = Sum + delta;
            _correction = (next-Sum)-delta;
            Sum = next;
            Count++;
        }
    }
}

public sealed record DataRequirement(string Parameter,TestValue Expected);

public sealed record RecordSet(string Key,string Title,OutputType Type,TestValue Rows,SignalRecord[] Records)
{
    public DataRequirement[] Parameters { get; init; } = [];
    public string[] Warnings { get; init; } = [];
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? Scope { get; init; }

    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? BindingHash { get; init; }

    // Bind the imported configuration to the original recording and mapping hashes, independently of view changes.
    internal string Basis() => Convert.ToHexString(SHA256.HashData(LibraryFile.Encode(this with
    {
        Title=Key,BindingHash=null,Records=Records.Select(r => r with
        {
            Data=[],Timing=r.Timing is { } t ? t with { Times=[] } : null
        }).ToArray()
    })));

    // Action journals are bounded to 64 KiB per entry. A sealed table travels as a typed receipt,
    // with the full schema, rows and source bytes retained once in the verified project snapshot.
    internal static TestParameter ReceiptPort(string key) => new(key,TestValueKind.Record,Members:[
        new("table",TestValueKind.Text),new("type",TestValueKind.Text),
        new("digest",TestValueKind.Text),new("count",TestValueKind.Number,Unit:"count")]);

    internal TestValue Receipt() => TestValue.Record(new Dictionary<string,TestValue>
    {
        ["table"]=TestValue.String(Key),["type"]=TestValue.String(Type.Identity),
        ["digest"]=TestValue.String(BindingHash ?? Basis()),["count"]=TestValue.Numeric(Rows.Items.Count,"count")
    });

    public string Reference(string row,string column) => $"{Key}/{row}/{column}";

    internal void Validate()
    {
        if (!OutputType.Id(Key) || !LibraryFile.Caption(Title) || Type is not { Kind:OutputKind.Table } ||
            Rows == null || Records is not { Length:<=1024 } || Records.Any(r => r == null) ||
            Records.DistinctBy(r => r.Row).Count() != Records.Length || Scope != null && !SignalRecord.Hash(Scope) ||
            Parameters is not { Length:<=64 } || Parameters.Any(p => p?.Expected == null || !OutputType.Id(p.Parameter)) ||
            Parameters.DistinctBy(p => p.Parameter).Count() != Parameters.Length ||
            Warnings is not { Length:<=128 } || Warnings.Any(w => string.IsNullOrWhiteSpace(w) || w.Length > 1024))
            throw new InvalidDataException($"工程记录表 {Key} 无效");
        Type.Project(Rows);
        var ids = Rows.Items.ToDictionary(r => r.Fields[Type.RowKey!].Text!);
        foreach (var recording in Records)
        {
            recording.Check();
            if (!ids.ContainsKey(recording.Row)) throw new InvalidDataException($"记录 {recording.Row} 缺少对应行");
        }
        if ((Scope != null || BindingHash != null) && BindingHash != Basis())
            throw new InvalidDataException($"{Title} 记录、参数或来源已改变，请重新导入");
        var recordings = Records.ToDictionary(r => r.Row);
        foreach (var (id,row) in ids)
        {
            if (!OutputType.Id(id)) throw new InvalidDataException("引用通道的记录行键需为稳定标识");
            var record = recordings.GetValueOrDefault(id);
            foreach (var field in Type.Fields!.Where(f => f.Type.Trace))
            {
                var channel = record?.Columns.SingleOrDefault(c => c.Key == field.Key);
                var reference = row.Fields.GetValueOrDefault(field.Key)?.Text;
                if (channel == null ? reference != null : reference != Reference(id,field.Key) ||
                    channel.Unit != field.Type.Unit || record!.PeriodMs.HasValue != field.Type.TimeAxis)
                    throw new InvalidDataException($"{Key} / {id} / {field.Key} 通道引用、单位或时基与记录不一致");
            }
        }
    }

    internal static MeasurementSeries Read(RecordSet[] tables,string reference,CancellationToken token,TestStepResult? step)
    {
        var key = reference.Split('/');
        if (key.Length != 3 || tables.SingleOrDefault(t => t.Key == key[0]) is not { } table ||
            table.Records.SingleOrDefault(r => r.Row == key[1]) is not { } record ||
            !table.Type.Field(key[2]).Type.Trace)
            throw new InvalidDataException("缺少冻结的记录通道 " + reference);
        return record.Read(reference,key[2],token,step);
    }

    internal static void Check(RecordSet[] sets,long existing)
    {
        if (sets.Length is 0 or >128 || sets.Any(t => t == null) || sets.DistinctBy(t => t.Key).Count() != sets.Length)
            throw new InvalidDataException("工程记录表标识或规模无效");
        foreach (var table in sets)
        {
            table.Validate();
            existing += table.Records.Sum(r => (long)r.Count*r.Columns.Length);
            if (existing > 48_000_000) throw new InvalidDataException("工程最多保留 4800 万个通道数值");
        }
    }
}
