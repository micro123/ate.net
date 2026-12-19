using System.Globalization;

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

    public static string ChannelCommand(string role) => role switch
    {
        "电源" => "SOUR:VOLT {value},(@{channel})",
        "负载" => "SOUR:CURR {value},(@{channel})",
        "电压表" => "MEAS:VOLT:DC? (@{channel})",
        _ => throw new InvalidDataException("未知模拟仪器")
    };

    private static bool ValidChannel(string? value) => value != null && value.StartsWith("CH", StringComparison.Ordinal) &&
        int.TryParse(value.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out int number) &&
        number is >= 1 and <= 4096 && value == $"CH{number}";

    private static void CheckSettings(Instrument device)
    {
        if (string.IsNullOrWhiteSpace(device.Id) || device.Id.Length > 40 ||
            !ValidChannel(device.Channel) || !double.IsFinite(device.Scale) ||
            device.Scale == 0 || !double.IsFinite(device.Offset))
            throw new InvalidDataException("模拟通道或换算无效");
        if (!Command(device.Kind).Equals(device.Command, StringComparison.OrdinalIgnoreCase) &&
            !ChannelCommand(device.Kind).Equals(device.Command, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{device.Id} 命令无效，请使用对应角色的命令模板");
        if (device.Link is { } link && (link.Ending is not ("LF" or "CRLF") ||
            link.Response is not ("数值" or "数值与单位" or "通道,数值,单位") ||
            link.DelayMs is < 0 or > 10000 || link.TimeoutMs is < 1 or > 10000))
            throw new InvalidDataException("模拟响应设置无效，延时范围 0–10000 ms，超时范围 1–10000 ms");
    }

    public static async Task WaitResponse(Instrument device, CancellationToken token)
    {
        if (device.Link is not { DelayMs: > 0 } link) return;
        await Task.Delay(Math.Min(link.DelayMs, link.TimeoutMs), token);
        if (link.DelayMs > link.TimeoutMs) throw new TimeoutException($"{device.Id} 模拟响应超时");
    }

    public static (string Request, string Response, double Value) Exchange(Instrument device, double raw)
    {
        CheckSettings(device);
        var link = device.Link ?? new();
        string end = link.Ending == "LF" ? "\n" : "\r\n";
        string number = raw.ToString("R", CultureInfo.InvariantCulture);
        string request = device.Command.Replace("{channel}", device.Channel[2..], StringComparison.OrdinalIgnoreCase)
            .Replace("{value}", number, StringComparison.OrdinalIgnoreCase) + end;
        string unit = device.Kind == "负载" ? "A" : "V";
        string response = link.Response switch
        {
            "数值与单位" => number + " " + unit,
            "通道,数值,单位" => $"{device.Channel},{number},{unit}",
            _ => number
        };
        return (request, response + end, ParsePayload(device, response));
    }

    public static double Parse(Instrument device, string response)
    {
        CheckSettings(device);
        return ParsePayload(device, response);
    }

    private static double ParsePayload(Instrument device, string response)
    {
        var unit = device.Kind == "负载" ? "A" : "V";
        string value = response.Trim();
        if (device.Link?.Response == "通道,数值,单位")
        {
            var fields = value.Split(',', StringSplitOptions.TrimEntries);
            if (fields.Length != 3 || fields[0] != device.Channel || fields[2] != unit)
                throw new InvalidDataException("响应通道、字段数或单位不匹配");
            value = fields[1];
        }
        else if (device.Link?.Response == "数值与单位")
        {
            if (!value.EndsWith(unit, StringComparison.Ordinal)) throw new InvalidDataException("响应单位不匹配");
            value = value[..^1];
        }
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double sample))
            throw new InvalidDataException("响应数值格式无效");
        return Scale(device, sample);
    }

    public static double ConvertValue(Instrument device, double value)
    {
        CheckSettings(device);
        return Scale(device, value);
    }

    private static double Scale(Instrument device, double value)
    {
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
        var resources = new Dictionary<(string, string), string>();
        var devices = new Dictionary<string, Instrument>();
        foreach (var d in project.Devices)
        {
            if (d == null || !devices.TryAdd(d.Id, d)) throw new InvalidDataException("仪器标识重复");
            ConvertValue(d, 0);
            CheckPort(d, false);
            if (string.IsNullOrWhiteSpace(d.Resource) || d.Resource.Any(char.IsControl)) throw new InvalidDataException($"{d.Id} 资源名缺失");
            if (!resources.TryAdd((d.Resource, d.Channel), d.Id))
                throw new InvalidDataException($"{d.Resource} / {d.Channel} 被 {resources[(d.Resource,d.Channel)]} 和 {d.Id} 重复占用");
        }
        foreach (var b in project.Blocks.Where(b => b.Device != "" && b.Kind != BlockKind.Device))
            if (!devices.TryGetValue(b.Device, out var d) || Role(b.Kind) != d.Kind)
                throw new InvalidDataException(b.Title + " 仪器不存在或操作不匹配");
    }
}
