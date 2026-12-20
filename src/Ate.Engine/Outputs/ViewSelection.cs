using System.Text.Json.Serialization;
using SimpleSharp.TestEngine.Results;

namespace Ate.Outputs;

public sealed record OutputPort(string Instance, string Output, string Title, OutputType Type)
{
    // Runtime provenance only. Project files never choose assemblies or installation paths.
    [JsonIgnore] internal Components.LibraryPin? Library { get; init; }
    [JsonIgnore] internal string? Component { get; init; }
    public OutputAddress Address(string station = "") => new(Instance, Output, Type.Owner, Type.Key, Type.Version, station);
}

public sealed record OutputAddress(string Instance, string Output, string Owner, string Type, int Version,
    string Station = "", string Invocation = "latestCompleted")
{
    public string At(string current) => Station == "" ? current : Station;
}

public sealed record ViewWindow(double Start, double End, string Unit)
{
    public (int First, int Last) Select(MeasurementSeries series) =>
        series.Range(Unit == "s" ? Start * 1000 : Start, Unit == "s" ? End * 1000 : End);

    public void Validate(OutputType t) =>
        new ResultWindow(Start, End, Unit).Validate(ValueSignature.Of(t).Signature().Axis);
}

public sealed record RowSelection(string Table, string SelectedBy = "", string Fixed = "");

public sealed record ValueSignature(string Owner, string Key, int Version, OutputKind Kind, string Unit, bool TimeAxis)
{
    public static ValueSignature Of(OutputType type) =>
        new(type.Owner, type.Key, type.Version, type.Kind, type.Unit, type.TimeAxis);
    internal ResultSignature Signature() =>
        new(Owner, Key, Version, Kind.ToString(), Unit,
            TimeAxis ? ResultAxis.Time : Kind is OutputKind.Series or OutputKind.Channel ? ResultAxis.Sample : ResultAxis.None);
    public string Describe() => $"{Owner}.{Key}@{Version} {Kind} {Unit}" + (TimeAxis ? " 时间轴" : "");
}

public sealed record ViewColumn(string Key, ValueSignature Expected);
public sealed record ViewSelection(OutputAddress Source, string Field, ValueSignature Expected)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public RowSelection[]? Rows { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ViewColumn[]? Columns { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ViewWindow? Window { get; init; }

    public static ViewSelection For(OutputPort port, string field = "", string station = "",
        RowSelection[]? rows = null, string[]? columns = null, ViewWindow? window = null)
    {
        OutputType t = TypeAt(port.Type, field);
        return new(port.Address(station), field, ValueSignature.Of(t))
        {
            Rows = rows, Window = window, Columns = columns?.Select(k => new ViewColumn(k, ValueSignature.Of(t.Field(k).Type))).ToArray()
        };
    }

    public static OutputType TypeAt(OutputType root, string path)
    {
        if (path.Length > 640) throw new InvalidDataException("字段路径过长");
        foreach (string key in Parts(path)) root = root.Field(key).Type;
        return root;
    }

    private static string[] Parts(string path) => path == "" ? [] : path.Split('.');

    public OutputType Check(OutputPort port, Action<RowSelection>? linked = null)
    {
        var t = port.Type;
        if (Source != port.Address(Source.Station))
            throw new InvalidDataException($"需要 {Source.Owner}.{Source.Type}@{Source.Version} / {Source.Invocation}，实际 {t.Identity} / latestCompleted");
        // The product exposes selected measurement subfields but keeps progress and evidence opaque.
        var target = TypeAt(t, Field);
        if (Expected == null || Rows?.Any(r => r == null) == true ||
            Columns != null && (target.Kind is not (OutputKind.Table or OutputKind.Record) ||
                Columns.Length is < 1 or > 128 || Columns.Any(c => c?.Key == null || c.Expected == null)))
            throw new InvalidDataException("选择的类型、行或列无效");
        var selection = new ResultSelection(Field, Expected.Signature(),
            Rows?.Select(r => new ResultRow(r.Table, r.SelectedBy, r.Fixed)).ToArray(),
            Columns?.Select(c => new ResultColumn(c.Key, c.Expected.Signature())).ToArray(),
            Window == null ? null : new(Window.Start, Window.End, Window.Unit));
        selection.Check(t.Projection().Schema, pick => linked?.Invoke(new(pick.Table, pick.SelectedBy, pick.Fixed)));
        return target;
    }

    public OutputCell Resolve(OutputCell cell, Func<string,string?> selected)
    {
        int row = 0;
        foreach (string part in Parts(Field))
        {
            if (cell.Type.Kind == OutputKind.Table)
            {
                var pick = Rows![row++];
                cell = cell.Row(pick.Fixed == "" ? selected(pick.SelectedBy) : pick.Fixed);
            }
            cell = cell.Field(part);
        }
        return cell;
    }
}
