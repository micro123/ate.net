using System.Text.Json.Serialization;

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

    public void Validate(OutputType t)
    {
        if (!t.Trace || !double.IsFinite(Start) || !double.IsFinite(End) || Start > End ||
            (t.TimeAxis ? Unit is not ("s" or "ms") :
                Unit != "#" || !double.IsInteger(Start) || !double.IsInteger(End)) ||
            Unit == "s" && (!double.IsFinite(Start * 1000) || !double.IsFinite(End * 1000)))
            throw new InvalidDataException(t.TimeAxis ? "区间需要原始时基 s 或 ms" : "仅允许样本序号 #");
    }
}

public sealed record RowSelection(string Table, string SelectedBy = "", string Fixed = "");

public sealed record ValueSignature(string Owner, string Key, int Version, OutputKind Kind, string Unit, bool TimeAxis)
{
    public static ValueSignature Of(OutputType type) =>
        new(type.Owner, type.Key, type.Version, type.Kind, type.Unit, type.TimeAxis);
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
        string path = "";
        var picks = new Queue<RowSelection>(Rows ?? []);
        foreach (string key in Parts(Field))
        {
            if (t.Kind == OutputKind.Table)
            {
                if (!picks.TryDequeue(out var pick) || pick?.Table != path || pick.Fixed == null || pick.SelectedBy == null ||
                    (pick.SelectedBy == "") == (pick.Fixed == ""))
                    throw new InvalidDataException($"表 {path} 请选择跟随表格或固定行键");
                if (pick.Fixed != "")
                {
                    if (!t.StableRows || string.IsNullOrWhiteSpace(pick.Fixed) || pick.Fixed.Length > 128 || pick.Fixed.Any(char.IsControl))
                        throw new InvalidDataException($"表 {path} 不允许固定该行键");
                }
                else linked?.Invoke(pick);
            }
            t = t.Field(key).Type;
            path = path == "" ? key : path + "." + key;
        }
        if (picks.Count != 0) throw new InvalidDataException("多余的行选择");
        void Compare(string field, ValueSignature expected, OutputType actual)
        {
            var got = ValueSignature.Of(actual);
            if (expected == null || expected != got)
                throw new InvalidDataException($"{field} 需要 {expected?.Describe()}，实际 {got.Describe()}");
        }
        Compare(Field,Expected,t);
        if (Columns != null)
        {
            if (t.Kind is not (OutputKind.Table or OutputKind.Record) ||
                Columns is not { Length: > 0 and <= 128 } || Columns.Any(c => c?.Key == null) ||
                Columns.DistinctBy(c => c.Key).Count() != Columns.Length)
                throw new InvalidDataException("可见列必须是互不重复的记录字段");
            foreach (var col in Columns) Compare(col.Key,col.Expected,t.Field(col.Key).Type);
        }
        Window?.Validate(t);
        return t;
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
