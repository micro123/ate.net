using System.Globalization;
using SimpleSharp.TestEngine;

namespace Ate.Devices;

/// <summary>Every editable leaf has one path in the device contract. Numbers retain the declared unit.</summary>
internal sealed record DeviceField(string Path, string Title, TestParameter Port, TestValue Default, bool Integer)
{
    internal TestValue Read(TestValue record)
    {
        foreach (var key in Path.Split('.')) record = record.Fields[key];
        return record;
    }

    internal string Text(TestValue record)
    {
        TestValue value = Read(record);
        return Port.Kind == TestValueKind.Number ? value.Number.ToString("R", CultureInfo.InvariantCulture)
            : Port.Kind == TestValueKind.Boolean ? (value.Boolean ? "true" : "false") : value.Text!;
    }

    internal TestValue Parse(string text)
    {
        var parsed = Port.Kind switch
        {
            TestValueKind.Number when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                && double.IsFinite(value) => TestValue.Numeric(value, Port.Unit),
            TestValueKind.Boolean when text is "true" or "false" => TestValue.Bool(text == "true"),
            TestValueKind.Text when Port.Choices!.Contains(text) => TestValue.String(text),
            _ => throw new InvalidDataException($"{Title} 的类型或选项无效。")
        };
        Check(parsed);
        return parsed;
    }

    internal void Check(TestValue value)
    {
        if (Integer && !double.IsInteger(value.Number)) throw new InvalidDataException($"{Title} 须为整数。");
        try { Port.Validate(value); }
        catch (TestPlanException)
        {
            throw new InvalidDataException(Port.Kind == TestValueKind.Number
                ? $"{Title} 需要 {Port.Minimum} 至 {Port.Maximum} {Port.Unit} 范围内的数值。"
                : $"{Title} 的类型或选项无效。");
        }
    }
}

internal sealed record FieldEditor(string Path, string Title, string Default, bool Integer = false);

/// <summary>Converts bounded structured literals for the project, the probe and the Worker call.</summary>
internal sealed class DeviceForm
{
    private readonly TestParameterSet _schema;
    internal readonly DeviceField[] Fields;
    internal TestValue Default { get; }
    internal Action<TestValue>? CheckCombination { get; init; }
    internal Func<IReadOnlyDictionary<string, TestValue>, string>? Summary { get; init; }
    internal string Describe(TestValue settings) => Summary?.Invoke(settings.Fields) ??
        string.Join("  ", Fields.Select(f => f.Title + " " + f.Text(settings)));

    internal DeviceForm(TestDeviceMethod method, params FieldEditor[] editors)
    {
        _schema = new(method.Inputs);
        var leaves = new Dictionary<string, TestParameter>();
        foreach (var field in _schema.Fields)
        {
            var port = field.Parameter;
            if (!port.Required || port.Default != null || field.Sensitive || port.Nullable || port.Name.Contains('.'))
                throw new InvalidDataException("设备参数需要具名、公开的必填字段。");
            if (field.IsGroup) continue;
            if (port.Kind == TestValueKind.Number && port.Minimum != null && port.Maximum != null ||
                port.Kind == TestValueKind.Boolean || port.Kind == TestValueKind.Text && port.Choices is { Count: > 0 })
                leaves.Add(string.Join('.', field.Segments), port);
            else throw new InvalidDataException("不支持的设备参数类型。");
        }
        if (editors.Length != leaves.Count || !leaves.Keys.ToHashSet().SetEquals(editors.Select(e => e.Path)))
            throw new InvalidDataException("可编辑字段与设备接口不一致。");
        Fields = editors.Select(e =>
        {
            var field = new DeviceField(e.Path, e.Title, leaves[e.Path], TestValue.Null, e.Integer);
            return field with { Default = field.Parse(e.Default) };
        }).ToArray();
        Default = Build(f => f.Default);
    }

    internal TestValue Build(Func<DeviceField, TestValue> read)
    {
        var values = Fields.ToDictionary(f => f.Path, read);
        return Validate(_schema.BuildRequiredRecord(field => values[string.Join('.', field.Segments)]));
    }

    internal TestValue Validate(TestValue? settings)
    {
        if (settings == null) throw new InvalidDataException("设备方法缺少必填参数。");
        if (settings.Kind != TestValueKind.Record) throw new InvalidDataException("设备方法需要结构化参数。");
        try { _schema.Resolve(settings.Fields); }
        catch (TestPlanException) { throw new InvalidDataException("设备字段、类型、单位、范围或选项与接口不匹配。"); }
        foreach (var field in Fields) field.Check(field.Read(settings));
        CheckCombination?.Invoke(settings);
        return settings;
    }
}

internal sealed record DeviceSampling(string Channel, int Count, double PeriodSeconds, string Coupling, bool Native = false)
{
    internal const int MaxNative = 1_000_000;
}
internal sealed record DeviceResult(double Value, double[]? Samples = null, DeviceSampling? Sampling = null);
