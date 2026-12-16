using System.Globalization;

namespace Ate.Visual;

internal sealed record PcsCapability(string Key, string Label, string Unit = "", string Relation = "确认", double Target = 1)
{
    internal bool Flag => Relation == "确认";
    internal bool Valid(double value) => double.IsFinite(value) && (!Flag || value is 0 or 1) &&
        value >= (Key == "minimum" ? -273.15 : 0) && (Key != "channels" || double.IsInteger(value));
    internal bool Matches(double? value) => Relation switch
    {
        "<" => value < Target, ">" => value > Target, "≥" => value >= Target, "≤" => value <= Target,
        _ => value == Target
    };
    internal string Requirement => Flag ? "需确认" : $"{Relation} {Target.ToString("G9",CultureInfo.InvariantCulture)} {Unit}";
    internal string Reading(double? value) => value == null ? "未填" : Flag ? value == 1 ? "已确认" : "不满足" :
        value.Value.ToString("G9",CultureInfo.InvariantCulture) + " " + Unit;
}

public sealed partial record PcsPlan
{
    internal PcsCapability[] Capabilities(string role) => role switch
    {
        "电网模拟装置" =>
        [
            new("programmable","逐相可编程调幅、调相及调频"),
            new("bidirectional","电能双向流动"),
            new("voltageHarmonics","电压谐波占允许值","%","<",50),
            new("currentHarmonics","电流谐波占允许值","%","<",100),
            new("voltageError","基波电压偏差绝对值","V","<",RatedV/500),
            new("voltageStep","电压步长","V","≤",Math.Max(RatedV/10000,.5)),
            new("frequencyError","频率偏差绝对值","Hz","<",.01),
            new("frequencyStep","频率步长","Hz","≤",.01),
            new("response","响应时间","ms","<",20),
            new("unbalance","三相电压不平衡度","%","<",1),
            new("phaseError","相位偏差绝对值","°","<",.5),
            new("capacity","额定功率","kW","≥",RatedKW*120/100),
            new("maxVoltage","最大输出电压","V","≥",RatedV*135/100)
        ],
        "低压故障发生装置" or "高压故障发生装置" or "连续故障发生装置" =>
        [
            new("profile",role switch
            {
                "低压故障发生装置" => "0–90% 标称电压与三类跌落",
                "高压故障发生装置" => "110–130% 标称电压对称抬升",
                _ => "对称低高连续故障"
            }),
            new("adjustable","可调能力符合 §6.3"),
            new("xr","最小电抗电阻比","倍",">",3),
            new("shortCircuit","短路容量相对额定功率","倍",">",3),
            new("transition","变化与恢复的最长时间","ms","<",20)
        ],
        "电池模拟装置" =>
        [
            new("voltageError","输出电压偏差绝对值","V","<",MaxDcV/1000),
            new("voltageStep","电压步长","V","≤",Math.Max(MaxDcV/1000,.5)),
            new("currentError","输出电流偏差绝对值","A","<",MaxDcA/1000),
            new("currentStep","电流步长","A","≤",Math.Max(MaxDcA/1000,.5)),
            new("response","电压响应时间","ms","≤",20),
            new("transient","动态电压瞬变幅值","%","<",10),
            new("bidirectional","电能双向流动"),
            new("capacity","额定功率","kW","≥",RatedKW*120/100),
            new("maxVoltage","最大输出电压","V","≥",MaxDcV*105/100),
            new("battery","模拟电化学电池充放电特性")
        ],
        "交流负载" => [new("independent","阻性、感性、容性独立控制"), new("parts","负载特性符合 §6.5"),
            new("capacity","额定功率","kW","≥",RatedKW*120/100),new("voltage","额定电压","V","≥",RatedV)],
        "温度检测设备" =>
        [
            new("storage","可保存全程数据"),
            new("channels","可用通道","个","≥",Math.Max(1,MeasurementsFor(44).Select(r => r.Location).Distinct().Count())),
            new("minimum","最低可测温度","°C","≤",-40),new("maximum","最高可测温度","°C","≥",160),
            new("commonClock","通道时基统一"),new("sample","采样频率","Hz","≥",1)
        ],
        "信号发生及采集装置" =>
        [
            new("protocol","协议、指令与采集显示"),
            new("can","CAN 250 / 500 / 1000 kbps"), new("rs485","RS-485 9600 / 19200 / 115200 bps"),
            new("ethernet","网口 100 / 1000 Mbps")
        ],
        "温湿度试验箱" => [new("reference","GB/T 2424.6 证明")],
        "盐雾检测设备" => [new("reference","GB/T 2423.18 证明")],
        "可调电阻" => [new("zero","覆盖零阻值"),new("max","最大阻值","kΩ","≥",50),new("error","调节误差","kΩ","≤",1)],
        "电磁兼容检测设备" => [new("immunity","GB/T 17626 系列适用项目"),new("emission","GB 4824 证明")],
        "耐压测试仪" => [new("reference","已按系统电压确认 §6.12 依据")],
        "接触电流测试仪" => [new("reference","GB/T 12113 证明")],
        "触及试具" => [new("reference","GB/T 4208 证明")],
        "紫外照射设备" => [new("xenon","GB/T 16422.2 氙弧灯"),new("carbon","GB/T 16422.4 碳弧灯")],
        "尺寸量具" => [new("reference","GB/T 21389 或 GB/T 6092 依据")],
        _ => []
    };

    internal IEnumerable<string> InstrumentIssues(PcsInstrument instrument)
    {
        foreach (string issue in instrument.Issues(Session.Date)) yield return issue;
        var fields = Capabilities(instrument.Role);
        var missing = new List<string>();
        foreach (var field in fields)
        {
            double? value = instrument.Capability(field.Key);
            if (value == null) missing.Add(field.Label);
            else if (!field.Matches(value))
                yield return $"{instrument.Serial} {field.Label} {field.Reading(value)}，要求 {field.Requirement}";
        }
        if (missing.Count > 0) yield return $"{instrument.Serial} 待核对 " + string.Join("、",missing);
    }
}
