namespace Ate.Outputs;

// Width and height are in the Studio 12 x 8 grid. Order determines the built-in default.
public sealed record ViewDescriptor(string Key, string Name, int Width, int Height, int Version = 1);

public static class ViewContract
{
    private static readonly ViewDescriptor Reading = new("reading", "数值读数", 3, 2);
    private static readonly ViewDescriptor Trend = new("trend", "趋势图", 6, 3);
    private static readonly ViewDescriptor Table = new("table", "数据表", 5, 3);
    private static readonly ViewDescriptor Gauge = new("gauge", "上下限标尺", 4, 2);
    private static readonly ViewDescriptor Status = new("status", "状态标签", 3, 2);
    private static readonly ViewDescriptor Text = new("text", "文本", 3, 2);

    public static IReadOnlyList<ViewDescriptor> Choices(OutputType type)
    {
        type.Validate();
        List<ViewDescriptor> options = type.Kind switch
        {
            OutputKind.Number or OutputKind.Measurement or OutputKind.Duration => [Reading, Text],
            OutputKind.Status or OutputKind.Verdict or OutputKind.Boolean or OutputKind.Choice => [Status, Text],
            OutputKind.Progress => [new("progress", "进度", 3, 2), Text],
            OutputKind.Identifier or OutputKind.Text or OutputKind.Timestamp => [Text],
            OutputKind.Record => [new("record", "字段详情", 5, 3)],
            OutputKind.Table or OutputKind.List => [Table],
            OutputKind.Channel or OutputKind.Series =>
                [Trend, new("samples", "样本表", 5, 3), Reading, new("cursor", "游标读数", 3, 2)],
            OutputKind.Evidence => [new("evidence", "证据详情", 4, 2)],
            _ => throw new InvalidDataException("不支持的数据类型 " + type.Identity)
        };
        if (type.Limits is { Low:not null, High:not null }) options.Add(Gauge);
        if (type.Kind == OutputKind.Series && type.Limits != null) options.Add(new("alerts","异常读数",5,3));
        if (type.DisplayRange != null)
        {
            options.Add(new("dial", "圆形表", 4, 3));
            options.Add(new("linear", "线性表", 4, 2));
        }
        if (type.DefaultView is { } key)
        {
            int index = options.FindIndex(item => item.Key == key);
            if (index < 0) throw new InvalidDataException($"{type.Identity} 默认视图 {key} 不兼容");
            var choice = options[index];
            options.RemoveAt(index);
            options.Insert(0, choice);
        }
        return options.AsReadOnly();
    }

    public static ViewDescriptor Match(OutputType type, string? view = null, int version = 1)
    {
        var list = Choices(type);
        var descriptor = view == null ? list[0] : list.FirstOrDefault(x => x.Key == view);
        if (descriptor == null || descriptor.Version != version)
            throw new InvalidDataException($"{type.Identity} {type.Unit} 不能绑定 {view ?? list[0].Key} v{version}");
        return descriptor;
    }

    public static void CheckPublicTypes(OutputType root)
    {
        Match(root);
        foreach (var field in root.VisibleFields) CheckPublicTypes(field.Type);
        if (root.Element != null) CheckPublicTypes(root.Element);
    }
}
