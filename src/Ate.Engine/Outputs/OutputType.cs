using System.Text.Json.Serialization;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Results;

namespace Ate.Outputs;

// These names describe the value on the wire. They are independent of any UI component.
[JsonConverter(typeof(JsonStringEnumConverter<OutputKind>))]
public enum OutputKind
{
    Number, Measurement, Boolean, Choice, Status, Verdict, Text, Identifier, Timestamp, Duration,
    Progress, Record, List, Table, Series, Channel, Evidence
}

public sealed record OutputField(string Key, string Title, OutputType Type, bool Required = true,
    bool Nullable = false, bool Public = true, bool Sensitive = false)
{
    [JsonIgnore] public bool Visible => Public && !Sensitive;
}

public sealed record OutputLimits(double? Low = null, double? High = null)
{
    internal void Check(string path)
    {
        if (Low == null && High == null || Low > High ||
            Low is double a && !double.IsFinite(a) || High is double b && !double.IsFinite(b))
            throw new InvalidDataException(path + " 上下限无效");
    }

    public string Describe(string unit) => (Low, High) switch
    {
        (double lo, double hi) => $"{lo:G} – {hi:G} {unit}",
        (double lo, null) => $"≥ {lo:G} {unit}",
        (null, double hi) => $"≤ {hi:G} {unit}",
        _ => ""
    };
}

public sealed record OutputType(string Owner, string Key, int Version, OutputKind Kind, string Unit = "")
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public OutputField[]? Fields { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public OutputType? Element { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? Choices { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? RowKey { get; init; }
    public bool StableRows { get; init; }
    public bool TimeAxis { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public OutputLimits? Limits { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public OutputLimits? DisplayRange { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? DefaultView { get; init; }
    [JsonIgnore] public string Identity => $"{Owner}.{Key}@{Version}";
    [JsonIgnore] public bool Trace => Kind is OutputKind.Series or OutputKind.Channel;
    [JsonIgnore] public bool Numeric => Kind is OutputKind.Number or OutputKind.Measurement or OutputKind.Duration;
    [JsonIgnore] public IEnumerable<OutputField> VisibleFields => (Fields ?? []).Where(f => f.Visible);

    public static OutputType Basic(OutputKind kind, string unit = "") =>
        new("ate", kind.ToString().ToLowerInvariant(), 1, kind, unit);

    public static OutputType Reading(string unit, OutputLimits? limits = null) =>
        Basic(OutputKind.Measurement, unit) with { Limits = limits };

    public static OutputType Channel(string unit, bool time = true) =>
        Basic(OutputKind.Channel, unit) with { TimeAxis = time };

    public static OutputType Readings(string unit, OutputLimits? limits = null) =>
        Basic(OutputKind.Series, unit) with { Limits = limits };

    public OutputField Field(string key)
    {
        if (Kind == OutputKind.Measurement)
            return key switch
            {
                "value" => new(key, "数值", Basic(OutputKind.Number, Unit) with { DisplayRange = DisplayRange }, Nullable:true),
                "verdict" => new(key, "判定", Basic(OutputKind.Verdict)),
                "source" => new(key, "来源", Basic(OutputKind.Identifier)),
                "reason" => new(key, "依据", Basic(OutputKind.Text)),
                _ => throw new InvalidDataException($"{Identity} 无公开字段 {key}")
            };
        return VisibleFields.SingleOrDefault(f => f.Key == key)
            ?? throw new InvalidDataException($"{Identity} 无公开字段 {key}");
    }

    public IEnumerable<OutputField> SelectableFields() => Kind == OutputKind.Measurement
        ? new[] { "value", "verdict", "source", "reason" }.Select(Field) : VisibleFields;

    internal static bool Id(string? id, bool dotted = false) => !string.IsNullOrEmpty(id) && id.Length <= 80 &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' || dotted && c == '.');

    public void Validate()
    {
        int remaining = 512;
        Visit(this, Identity, 0);
        void Visit(OutputType t, string path, int depth)
        {
            if (--remaining < 0 || depth > 6 || !Id(t.Owner, true) || !Id(t.Key, true) ||
                t.Version <= 0 || !Enum.IsDefined(t.Kind) || t.Unit == null || t.Unit.Length > 64 ||
                t.Unit.Any(char.IsControl) || t.Unit != "" && !t.Trace && !t.Numeric ||
                t.TimeAxis && !t.Trace || t.Limits != null && t.Kind is not (OutputKind.Measurement or OutputKind.Series) ||
                t.DefaultView != null && !Id(t.DefaultView, true))
                throw new InvalidDataException(path + " 类型、单位、深度或版本无效");
            t.Limits?.Check(path);
            if (t.DisplayRange is { } range)
            {
                range.Check(path);
                if (!(range.Low < range.High) || !(t.Trace || t.Numeric))
                    throw new InvalidDataException(path + " 显示量程需要两个不同端点");
            }
            if (t.Kind == OutputKind.Choice)
            {
                if (t.Choices is not { Length: > 0 and <= 256 } options || options.Any(string.IsNullOrWhiteSpace) ||
                    options.Distinct(StringComparer.Ordinal).Count() != options.Length)
                    throw new InvalidDataException(path + " 枚举选项无效");
            }
            else if (t.Choices != null) throw new InvalidDataException(path + " 不允许枚举选项");
            if (t.Kind == OutputKind.List)
            {
                if (t.Element == null) throw new InvalidDataException(path + " 缺少列表元素类型");
                Visit(t.Element, path + "[]", depth + 1);
            }
            else if (t.Element != null) throw new InvalidDataException(path + " 不允许列表元素类型");
            if (t.Kind is OutputKind.Record or OutputKind.Table)
            {
                if (t.Fields is not { Length: > 0 and <= 128 }) throw new InvalidDataException(path + " 缺少字段");
                HashSet<string> keys = new(StringComparer.Ordinal);
                foreach (var f in t.Fields)
                {
                    if (f?.Type == null || !Id(f.Key) || !keys.Add(f.Key) || string.IsNullOrWhiteSpace(f.Title) ||
                        f.Title.Length > 96 || f.Title.Any(char.IsControl))
                        throw new InvalidDataException(path + " 字段键、标题或类型无效");
                    Visit(f.Type, path + "." + f.Key, depth + 1);
                }
                if (!t.VisibleFields.Any()) throw new InvalidDataException(path + " 没有公开字段");
            }
            else if (t.Fields != null) throw new InvalidDataException(path + " 不允许子字段");
            if (t.Kind == OutputKind.Table)
            {
                if (t.RowKey == null || t.Field(t.RowKey) is not
                    { Required: true, Nullable: false, Type.Kind: OutputKind.Identifier or OutputKind.Text })
                    throw new InvalidDataException(path + " 需要公开且非空的行键");
            }
            else if (t.RowKey != null || t.StableRows) throw new InvalidDataException(path + " 不允许指定行键");
        }
    }

    // Screen projection never mutates, narrows or reuses the receiving execution port.
    public OutputType PublicType() => this with
    {
        Fields = Fields == null ? null : VisibleFields.Select(f => f with { Type = f.Type.PublicType() }).ToArray(),
        Element = Element?.PublicType(), Choices = Choices?.ToArray()
    };

    // TestEngine stores a text marker instead of every private value, including numbers
    // and whole records. Only the archive reader uses this shape. The marker is stripped
    // before a snapshot reaches the UI. Execution ports always retain their original types.
    internal OutputType ArchivedType()
    {
        if (Fields == null && Element == null) return this;
        return this with
        {
            Fields = Fields?.Select(f => f with { Type = f.Visible ? f.Type.ArchivedType() : Basic(OutputKind.Text) }).ToArray(),
            Element = Element?.ArchivedType()
        };
    }

    public TestParameter Port(string name, bool required = true, bool nullable = false, bool sensitive = false)
    {
        var p = new TestParameter(name, TestValueKind.Text, required, Sensitive: sensitive, Nullable: nullable);
        TestParameter[] Members() => Fields!.Select(f => f.Type.Port(f.Key, f.Required, f.Nullable, !f.Visible)).ToArray();
        return Kind switch
        {
            OutputKind.Number or OutputKind.Duration => p with { Kind = TestValueKind.Number, Unit = Unit.Length > 0 ? Unit : null },
            OutputKind.Boolean => p with { Kind = TestValueKind.Boolean },
            OutputKind.Choice => p with { Choices = Choices },
            OutputKind.Verdict => p with { Choices = Enum.GetNames<TestVerdict>() },
            OutputKind.Measurement => p with { Kind = TestValueKind.Record, Members =
                SelectableFields().Select(f => f.Type.Port(f.Key, f.Required, f.Nullable)).ToArray() },
            OutputKind.Progress => p with { Kind = TestValueKind.Record, Members =
                [new("done", TestValueKind.Number, Minimum:0), new("total", TestValueKind.Number, Minimum:0, Nullable:true)] },
            OutputKind.Evidence => p with { Kind = TestValueKind.Record, Members =
                [new("name", TestValueKind.Text), new("type", TestValueKind.Text), new("integrity", TestValueKind.Text),
                 new("source", TestValueKind.Text)] },
            OutputKind.Record => p with { Kind = TestValueKind.Record, Members = Members() },
            OutputKind.List => p with { Kind = TestValueKind.Array, Element = Element!.Port("element") },
            OutputKind.Table => p with { Kind = TestValueKind.Array, Element = new("row", TestValueKind.Record, Members: Members()) },
            // The series key belongs to the source snapshot. Raw samples never become TestValue.List.
            _ => p
        };
    }

    internal ResultProjection Projection(bool nullable = false)
    {
        Validate();
        return new(Port("result", nullable: nullable), Descriptor());
    }

    private ResultDescriptor Descriptor() => new(ValueSignature.Of(this).Signature(), RowKey, StableRows,
        Kind is OutputKind.Record or OutputKind.Table or OutputKind.Measurement
            ? SelectableFields().ToDictionary(f => f.Key, f => f.Type.Descriptor(), StringComparer.Ordinal) : null,
        Element?.Descriptor());

    public TestValue Project(TestValue value, bool nullable = false)
    {
        ArgumentNullException.ThrowIfNull(value);
        return ProjectSnapshot(value, nullable).Value!;
    }

    internal ResultSnapshot ProjectSnapshot(TestValue? value, bool nullable = false, string source = "", long revision = 0)
    {
        try { return Projection(nullable).Project(value, source, revision, CheckValue); }
        catch (TestPlanException e) { throw new InvalidDataException($"{Identity} 类型、单位或必填字段不匹配 · {e.Path}", e); }
    }

    // These rules describe product semantics. The shared projector owns shape, visibility and row keys.
    private static void CheckValue(ResultSchema schema, TestValue v)
    {
        switch (schema.Signature.Kind)
        {
            case nameof(OutputKind.Measurement):
                if (v.Fields["value"].Kind == TestValueKind.Null && v.Fields["verdict"].Text is "Pass" or "Fail")
                    throw new InvalidDataException("缺测不能判为合格或超限");
                break;
            case nameof(OutputKind.Progress):
                double count = v.Fields["done"].Number;
                var total = v.Fields["total"];
                if (!double.IsInteger(count) || total.Kind != TestValueKind.Null &&
                    (!double.IsInteger(total.Number) || count > total.Number)) throw new InvalidDataException("进度无效");
                break;
            case nameof(OutputKind.Timestamp):
                if (!DateTimeOffset.TryParseExact(v.Text, "O", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out _))
                    throw new InvalidDataException("时间戳需要包含时区的往返格式");
                break;
            case nameof(OutputKind.Series) or nameof(OutputKind.Channel):
                if (string.IsNullOrWhiteSpace(v.Text)) throw new InvalidDataException("缺少通道引用");
                break;
        }
    }
}
