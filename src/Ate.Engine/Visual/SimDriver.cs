namespace Ate.Visual;

public static class SimDriver
{
    public static string Role(BlockKind kind) => kind switch
    {
        BlockKind.Supply => "电源", BlockKind.Load => "负载", BlockKind.Read or BlockKind.Retest => "电压表", _ => ""
    };
    public static string Command(string role) => role switch
    {
        "电源" => "VOLT {value}", "负载" => "CURR {value}", "电压表" => "MEAS:VOLT?",
        _ => throw new InvalidDataException("未知模拟仪器")
    };

    public static double ConvertValue(Instrument device, double value)
    {
        if (string.IsNullOrWhiteSpace(device.Id) || device.Id.Length > 40 ||
            device.Channel is not ("CH1" or "CH2") || Command(device.Kind) != device.Command ||
            !double.IsFinite(device.Scale) || device.Scale == 0 || !double.IsFinite(device.Offset))
            throw new InvalidDataException("模拟通道、命令或换算无效");
        double result = value * device.Scale + device.Offset;
        return double.IsFinite(result) ? result : throw new InvalidDataException("模拟结果无效");
    }

    internal static void Validate(VisualProject project)
    {
        var devices = new Dictionary<string, Instrument>();
        foreach (var d in project.Devices)
        {
            if (d == null || !devices.TryAdd(d.Id, d)) throw new InvalidDataException("仪器标识重复");
            ConvertValue(d, 0);
        }
        foreach (var b in project.Blocks.Where(b => b.Device != ""))
            if (!devices.TryGetValue(b.Device, out var d) || Role(b.Kind) != d.Kind)
                throw new InvalidDataException(b.Title + " 仪器不存在或操作不匹配");
    }
}
