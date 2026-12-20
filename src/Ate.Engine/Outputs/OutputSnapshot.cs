using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Results;

namespace Ate.Outputs;

public enum OutputQuality { Current, Frozen, Expired, Unavailable }

public sealed record OutputIdentity(Guid Batch, Guid Run, string Station, string Instance, string Output,
    Guid Invocation, long Revision);

public sealed record OutputCell(OutputType Type, TestValue? Value, string Reason = "")
{
    public bool HasValue => Value != null && Value.Kind != TestValueKind.Null;

    public OutputCell Field(string key)
    {
        var f = Type.Field(key);
        if (Type.Kind == OutputKind.Table) throw new InvalidDataException("请选择工况");
        return new(f.Type, Value?.Fields.GetValueOrDefault(key), HasValue ? "" : Reason);
    }

    public OutputCell Row(string? id)
    {
        if (Type.Kind != OutputKind.Table) throw new InvalidDataException("仅记录表可以选择行");
        var row = ResultSelection.FindRow(Value, Type.RowKey!, id);
        var type = Type with { Kind = OutputKind.Record, RowKey = null, StableRows = false, DefaultView = null };
        return new(type, row, !HasValue ? Reason : id == null ? "请选择工况" : row == null ? "未找到工况 " + id : "");
    }

    public static TestValue Measure(double? value, string unit, TestVerdict verdict, string source = "", string reason = "") =>
        TestValue.Record(new Dictionary<string, TestValue>
        {
            ["value"] = value == null ? TestValue.Null : TestValue.Numeric(value.Value, unit == "" ? null : unit),
            ["verdict"] = TestValue.String(verdict.ToString()), ["source"] = TestValue.String(source),
            ["reason"] = TestValue.String(reason)
        });
}

// Only the projected value is retained. A view cannot look up an arbitrary private channel by name.
public sealed record OutputNotice(string Message, string Table, string[] Rows);

public sealed class OutputSnapshot
{
    public OutputIdentity Identity { get; }
    public OutputCell Root { get; }
    public TestVerdict Verdict { get; }
    public OutputQuality Quality { get; }
    public string Reason { get; }
    public IReadOnlyList<OutputNotice> Notices { get; }
    private readonly Dictionary<string, OutputType> _channels = new(StringComparer.Ordinal);
    private readonly Func<string,CancellationToken,MeasurementSeries>? _read;

    public OutputSnapshot(OutputIdentity identity, OutputType type, TestValue? value,
        TestVerdict verdict = TestVerdict.NotEvaluated, string reason = "",
        Func<string,CancellationToken,MeasurementSeries>? read = null, OutputQuality quality = OutputQuality.Current, IEnumerable<OutputNotice>? notices = null)
    {
        var snapshot = type.ProjectSnapshot(value, nullable: true, source: identity.Output, revision: identity.Revision);
        Identity = identity;
        Root = new(type.PublicType(), snapshot.Value, reason);
        Verdict = verdict;
        Reason = reason;
        Quality = quality;
        _read = read;
        Index(Root.Type, Root.Value);
        Notices = Array.AsReadOnly((notices ?? []).Select(n =>
        {
            var table = Root;
            foreach (var part in n.Table == "" ? [] : n.Table.Split('.')) table = table.Field(part);
            if (table.Type.Kind != OutputKind.Table || n.Rows.Length < 1 || n.Rows.Any(k => !table.Row(k).HasValue))
                throw new InvalidDataException("提示未指向公开行");
            return n with { Rows = n.Rows.ToArray() };
        }).ToArray());
    }

    private void Index(OutputType type, TestValue? value)
    {
        if (value == null || value.Kind == TestValueKind.Null) return;
        if (type.Trace)
        {
            if (_channels.TryGetValue(value.Text!, out var previous) &&
                (previous.Unit != type.Unit || previous.TimeAxis != type.TimeAxis))
                throw new InvalidDataException("通道的时基或单位冲突");
            _channels[value.Text!] = type;
        }
        if (type.Kind == OutputKind.List)
            foreach (var item in value.Items) Index(type.Element!, item);
        if (type.Kind == OutputKind.Table)
            foreach (var item in value.Items) IndexFields(item);
        if (type.Kind == OutputKind.Record) IndexFields(value);
        void IndexFields(TestValue record)
        {
            foreach (var field in type.VisibleFields)
                Index(field.Type, record.Fields.GetValueOrDefault(field.Key));
        }
    }

    public MeasurementSeries ReadSeries(string reference, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_channels.TryGetValue(reference, out var declared) || _read == null)
            throw new InvalidDataException("没有可用的公开通道");
        var data = _read(reference, token);
        token.ThrowIfCancellationRequested();
        if (data.Unit != declared.Unit || declared.TimeAxis != data.PeriodMs.HasValue)
            throw new InvalidDataException("通道单位或时基与声明不符");
        return data;
    }
}
