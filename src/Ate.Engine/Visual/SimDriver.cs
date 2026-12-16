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

    public static void CheckPort(Instrument device, bool required)
    {
        if (!required && device.Port == "") return;
        if ((device.Kind, device.Port) is not (("电源", "VIN") or ("负载", "LOAD") or ("电压表", "VOUT" or "VIN" or "GND")))
            throw new InvalidDataException(device.Id + " 缺少接线或端口不匹配");
    }

    internal static void Validate(VisualProject project)
    {
        if (string.IsNullOrWhiteSpace(project.Model) || project.Model.Length > 64)
            throw new InvalidDataException("产品型号无效");
        var resources = new HashSet<(string, string)>();
        var devices = new Dictionary<string, Instrument>();
        foreach (var d in project.Devices)
        {
            if (d == null || !devices.TryAdd(d.Id, d)) throw new InvalidDataException("仪器标识重复");
            ConvertValue(d, 0);
            CheckPort(d, false);
            if (string.IsNullOrWhiteSpace(d.Resource) || !resources.Add((d.Resource, d.Channel)))
                throw new InvalidDataException("资源名缺失或通道重复占用");
        }
        foreach (var b in project.Blocks.Where(b => b.Device != ""))
            if (!devices.TryGetValue(b.Device, out var d) || Role(b.Kind) != d.Kind)
                throw new InvalidDataException(b.Title + " 仪器不存在或操作不匹配");
    }
}
