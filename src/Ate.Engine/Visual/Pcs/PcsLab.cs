using System.Text.Json.Serialization;

namespace Ate.Visual;

public sealed record PcsSession
{
    public DateOnly? Date { get; init; }
    public string Site { get; init; } = "";
    public string Inspector { get; init; } = "";
    public string Model { get; init; } = "";
    public string Serial { get; init; } = "";
    public string Specification { get; init; } = "";
    public string Procedure { get; init; } = "";
    public string SafetyPlan { get; init; } = "";
    public string Electrical { get; init; } = "";
    public bool PublicGrid { get; init; }
    public double? TemperatureC { get; init; }
    public double? HumidityPercent { get; init; }
    public double? PressureKpa { get; init; }

    internal static bool Valid(string? text, int limit = 128) =>
        text != null && text.Length <= limit && !text.Any(char.IsControl);

    internal void Validate()
    {
        string[] texts = [Site,Inspector,Model,Serial,Specification,Procedure,SafetyPlan,Electrical];
        if (texts.Any(s => !Valid(s)) || Serial.Length > 48 || Serial != Serial.Trim() ||
            !double.IsFinite(TemperatureC ?? 0) || !double.IsFinite(HumidityPercent ?? 0) ||
            !double.IsFinite(PressureKpa ?? 0) || HumidityPercent is < 0 or > 100 || PressureKpa <= 0)
            throw new InvalidDataException("试验信息或环境参数格式无效");
    }

    public IEnumerable<string> Issues()
    {
        if (Date == null || string.IsNullOrWhiteSpace(Site) || string.IsNullOrWhiteSpace(Inspector))
            yield return "填写检测日期、场地与检查人";
        if (string.IsNullOrWhiteSpace(Model) || Serial.Length == 0) yield return "填写受试型号和序列号";
        if (string.IsNullOrWhiteSpace(Specification) || string.IsNullOrWhiteSpace(Procedure) || string.IsNullOrWhiteSpace(SafetyPlan))
            yield return "核对技术资料、检测方案和安全措施文件";
        if (TemperatureC is null or < 0 or > 40) yield return "一般环境温度 0–40 °C";
        if (HumidityPercent is null or > 75) yield return "一般环境相对湿度不高于 75%";
        if (PressureKpa is null or < 86 or > 106) yield return "一般环境气压 86–106 kPa";
        if (PublicGrid && string.IsNullOrWhiteSpace(Electrical)) yield return "提供 5.2 公共电网电能质量记录编号";
    }
}

public sealed record PcsInstrument(string Role, string Model, string Serial, string Certificate,
    DateOnly Calibrated, DateOnly Expires, double? Accuracy = null, double? ResponseUs = null,
    double? BandwidthKhz = null, double? SampleKhz = null, double? FrequencyErrorHz = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string,double>? Capabilities { get; init; }
    internal double? Capability(string key) => Capabilities != null && Capabilities.TryGetValue(key,out double v) ? v : null;

    public static readonly string[] Roles = ["温度计","湿度计","气压计","电压传感器","电流传感器","数据采集装置",
        "声级计","电网模拟装置","低压故障发生装置","高压故障发生装置","连续故障发生装置","电池模拟装置",
        "交流负载","信号发生及采集装置","通信装置","电能质量分析仪","功率分析仪","绝缘电阻表","耐压测试仪",
        "温度检测设备","温湿度试验箱","盐雾检测设备","可调电阻","电磁兼容检测设备","触及试具","紫外照射设备",
        "接触电流测试仪","尺寸量具","接地电阻试验仪","可调电源","其他"];
    public static string AccuracyUnit(string role) => role switch
    {
        "温度计" or "温度检测设备" => "°C", "湿度计" => "%", "声级计" => "dB",
        "电压传感器" or "电流传感器" or "数据采集装置" => "级", _ => "参考值"
    };

    internal void Validate(PcsPlan plan)
    {
        double?[] fields = [Accuracy, ResponseUs, BandwidthKhz, SampleKhz, FrequencyErrorHz];
        if (!Roles.Contains(Role) || new[] { Model, Serial, Certificate }.Any(s => !PcsSession.Valid(s) || string.IsNullOrWhiteSpace(s)) ||
            Calibrated > Expires || fields.Any(v => v.HasValue && (!double.IsFinite(v.Value) || v < 0)))
            throw new InvalidDataException("检查仪器类别、编号、校准有效区间及精度参数");
        if (Capabilities == null) return;
        var allowed = plan.Capabilities(Role).ToDictionary(f => f.Key);
        foreach (var (key,value) in Capabilities)
            if (!allowed.TryGetValue(key,out var field) || !double.IsFinite(value) || field.Flag && value is not (0 or 1) ||
                value < (key == "minimum" ? -273.15 : 0) ||
                key == "channels" && !double.IsInteger(value))
                throw new InvalidDataException("仪器能力名称、数值或角色不匹配");
    }

    public IEnumerable<string> Issues(DateOnly? date)
    {
        if (date == null || date < Calibrated || date > Expires) yield return $"{Serial} 试验日期未在校准期内";
        double? tolerance = Role switch
        {
            "温度计" or "温度检测设备" => .5, "湿度计" => 3, "声级计" => 1,
            "电压传感器" or "电流传感器" or "数据采集装置" => .2, _ => null
        };
        if (tolerance != null && !(Accuracy <= tolerance)) yield return $"{Serial} 要求 {tolerance:G} {AccuracyUnit(Role)} 或更优";
        if (Role is "电压传感器" or "电流传感器" && (!(ResponseUs <= 10) || !(BandwidthKhz >= 100)))
            yield return $"{Serial} 响应 ≤ 10 µs、带宽 ≥ 100 kHz";
        if (Role == "数据采集装置" && (!(SampleKhz >= 20) || !(FrequencyErrorHz <= .005)))
            yield return $"{Serial} 采样率 ≥ 20 kHz，频率误差 ≤ 0.005 Hz";
    }
}

public sealed partial record PcsPlan
{
    public PcsSession Session { get; init; } = new();
    public PcsInstrument[] Instruments { get; init; } = [];

    internal void ValidateLab()
    {
        if (Session == null || Instruments is not { Length: <= 100 } || Instruments.Any(i => i == null) ||
            Instruments.Select(i => i.Serial).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Instruments.Length)
            throw new InvalidDataException("检查检测信息和仪器编号，仪器清单最多 100 行");
        Session.Validate();
        foreach (var i in Instruments) i.Validate(this);
    }

    public IEnumerable<string> LabIssues(IEnumerable<int> items)
    {
        foreach (string issue in Session.Issues()) yield return issue;
        var roles = new HashSet<string> { "温度计", "湿度计", "气压计" };
        foreach (int i in items)
        {
            if (i is >= 3 and <= 7 or >= 10 and <= 35 or 56 or 57)
                roles.UnionWith(["电压传感器", "电流传感器", "数据采集装置"]);
            if (i == 36) roles.Add("声级计");
            if (i is 6 or 7) roles.Add("通信装置");
            if (i == 27) roles.Add("低压故障发生装置");
            if (i == 28) roles.Add("高压故障发生装置");
            if (i == 29) roles.Add("连续故障发生装置");
        }
        var missing = roles.Except(Instruments.Select(i => i.Role)).ToArray();
        if (missing.Length != 0) yield return "待配置 " + string.Join("、", missing);
        foreach (var i in Instruments)
            foreach (var issue in InstrumentIssues(i)) yield return issue;
    }
}
