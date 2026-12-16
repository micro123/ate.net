namespace Ate.Visual;

public sealed record PcsItem(int Number, string Title, string Requirement, string Method)
{
    public string Group => Number switch
    {
        <= 2 => "外观与防护", <= 9 => "基本功能", <= 36 => "电气性能", <= 44 => "电气安全",
        <= 48 => "环境适应性", <= 52 => "机械防护", <= 55 => "电磁兼容", 56 => "辅助系统", _ => "补充检查"
    };

    // Table 19 gives a starting selection. Category and fitted functions still need review.
    public bool Listed(string mode, bool factory)
    {
        if (factory) return Number is 1 or 3 or 6 or 11 or 38 or 39 or 41;
        return Number switch
        {
            10 or 11 or 12 or 13 or 14 or 16 or 20 or >= 27 and <= 33 => mode != "离网型",
            17 => mode == "并离网型",
            21 or 23 or 26 => mode != "并网型",
            > 56 => false,
            _ => true
        };
    }

    public string? Qualification(PcsPlan plan) => Number switch
    {
        12 when plan.Category is "B2" or "B3" => "按产品功能复核一次调频支持",
        13 when plan.Category is not ("A1" or "A2") => "按产品功能复核惯量响应支持",
        29 when plan.Category is not ("A1" or "A2") => "8.1.8.4 连续故障指标针对 A1、A2 类",
        27 or 28 when plan.Category == "B3" => "需另核 B3 类适用条件",
        33 when plan.Category is "A1" or "A2" => "8.1.10 对 A1、A2 未要求防孤岛保护",
        48 when !plan.Outdoor => "请核对安装环境和盐雾要求",
        50 when !plan.Outdoor => "请核对户外塑料外壳适用性",
        55 => "按保护系统和整机试验对象复核",
        _ => null
    };
}

public static class PcsCatalog
{
    public static readonly string[] Categories = ["A1", "A2", "B1", "B2", "B3"];
    public static readonly string[] Modes = ["并网型", "离网型", "并离网型"];
    public static readonly PcsItem[] All = [
        new(1,"外观检查","6.1","7.1"), new(2,"防护等级","6.2","7.2"),
        new(3,"启停机","7.1","8.1"), new(4,"报警和保护","7.4","8.2"),
        new(5,"绝缘电阻监测","7.5","8.3"), new(6,"通信功能","7.6","8.4"),
        new(7,"运行信息监测","7.7","8.4"), new(8,"统计","7.8","8.5"),
        new(9,"数据显示和存储","7.9","8.5"), new(10,"功率输出范围","8.1.1.1","9.1"),
        new(11,"有功功率控制","8.1.1.2","9.2"), new(12,"一次调频","8.1.1.3","9.3"),
        new(13,"惯量响应","8.1.1.4","9.4"), new(14,"无功功率控制","8.1.1.5","9.5"),
        new(15,"过载能力","8.1.2","9.6"), new(16,"充放电转换时间","8.1.3","9.7"),
        new(17,"并离网切换时间","8.1.4","9.8"), new(18,"电流纹波","8.1.5","9.9"),
        new(19,"电压纹波","8.1.6","9.9"), new(20,"谐波电流","8.1.7.1","9.10.1"),
        new(21,"谐波电压","8.1.7.2","9.10.3"), new(22,"直流分量","8.1.7.3","9.10.4"),
        new(23,"电压偏差","8.1.7.4","9.10.5"), new(24,"电压不平衡度","8.1.7.5","9.10.6"),
        new(25,"电压波动及闪变","8.1.7.6","9.10.7"), new(26,"动态电压瞬变","8.1.7.7","9.10.8"),
        new(27,"低电压穿越","8.1.8","9.11.1"), new(28,"高电压穿越","8.1.8","9.11.2"),
        new(29,"连续故障穿越","8.1.8","9.11.3"), new(30,"电压适应性","8.1.9.1","9.12.1"),
        new(31,"频率适应性","8.1.9.2","9.12.2"), new(32,"频率变化率适应性","8.1.9.3","9.12.3"),
        new(33,"防孤岛保护","8.1.10","9.13"), new(34,"效率","8.1.11","9.14"),
        new(35,"损耗","8.1.12","9.15"), new(36,"噪声","8.1.13","9.16"),
        new(37,"电气间隙与爬电距离","8.2.1.1","10.1"), new(38,"绝缘电阻","8.2.1.2.1","10.2"),
        new(39,"工频耐受电压","8.2.1.2.2","10.3"), new(40,"冲击耐受电压","8.2.1.2.3","10.4"),
        new(41,"保护连接","8.2.1.3.2","10.5"), new(42,"接触电流","8.2.1.3.6","10.6"),
        new(43,"电容残余能量","8.2.1.4","10.7"), new(44,"温升","8.2.2","10.8"),
        new(45,"低温适应性","8.2.3.1","10.9.1"), new(46,"高温适应性","8.2.3.2","10.9.2"),
        new(47,"湿热适应性","8.2.3.3","10.9.3"), new(48,"盐雾适应性","8.2.3.4","10.9.4"),
        new(49,"直接接触防护","8.2.4.1","10.10.1"), new(50,"紫外线照射","8.2.4.2","10.10.2"),
        new(51,"外壳和支架强度","8.2.4.3","10.10.3"), new(52,"结构稳定性","8.2.4.4","10.10.4"),
        new(53,"电磁骚扰限值","9.1","11.2"), new(54,"抗扰度试验等级","9.2","11.3"),
        new(55,"保护系统电磁兼容","9.3","11.1–11.3"), new(56,"辅助供电电源","10.2","12"),
        new(57,"间谐波电压","8.1.7.2.1","9.10.2"), new(58,"标志检查","12.1","13.1"),
        new(59,"标志耐久性","12.1","13.2"), new(60,"包装防振","12.2","13.3")
    ];

    public static PcsItem Item(int number) => number >= 1 && number <= All.Length
        ? All[number - 1] : throw new InvalidDataException("未知的储能变流器检测项目");

    public static PcsItem Resolve(Block node) => node.Component is { Package:PcsLibrary.Id } call
        ? All.SingleOrDefault(i => PcsLibrary.Key(i.Number) == call.Node) ?? throw new InvalidDataException("未识别的检测项目")
        : int.TryParse(node.Values, out int id) ? Item(id)
        : throw new InvalidDataException("请选择检测项目");
}

public sealed partial record PcsPlan
{
    public string Category { get; init; } = "B2";
    public string Mode { get; init; } = "并离网型";
    public bool Outdoor { get; init; }
    public bool Factory { get; init; }
    public double RatedKW { get; init; } = 100;
    public double RatedV { get; init; } = 380;
    public double RatedA { get; init; } = 152;
    public double MinDcV { get; init; } = 600;
    public double MaxDcV { get; init; } = 900;
    public double MaxDcA { get; init; } = 200;
    public double MinimumKW { get; init; } = 1;
    public PcsCase[] Cases { get; init; } = [];

    public double[] DcPoints => [MaxDcV, (MaxDcV + MinDcV) / 2, MinDcV];
    public IEnumerable<PcsItem> Listed => PcsCatalog.All.Where(i => i.Listed(Mode, Factory));

    internal void Validate()
    {
        ValidateMeasurements();
        ValidateLab();
        ValidateEvidence();
        if (Regulation == null) throw new InvalidDataException("调频参数缺失");
        Regulation.Validate();
        if (FaultGapMs is < 200 or > 2000 || !UnbalancedFaults.Contains(UnbalancedFault) ||
            !double.IsFinite(IqCapacityPercent) || IqCapacityPercent < 105 || !double.IsFinite(HighRideDcV) ||
            HighRideDcV != 0 && (HighRideDcV < MinDcV || HighRideDcV >= MaxDcV))
            throw new InvalidDataException("请核对穿越增益、电压、间隔和故障类型");
        if (!PcsCatalog.Categories.Contains(Category) || !PcsCatalog.Modes.Contains(Mode))
            throw new InvalidDataException("未知的 PCS 类别或并网方式");
        if (new[] { ChargeLimitPercent, DischargeLimitPercent }.Any(v => v is < 100 or > 200 || v % 10 != 0))
            throw new InvalidDataException("功率范围端点须在额定功率 100% 至 200% 之间，按 10% 递增");
        if (new[] { InductiveKvar, CapacitiveKvar }.Any(v => !double.IsFinite(v) || v < 0))
            throw new InvalidDataException("无功能力须填非负幅值");
        double[] parameters = [RatedKW, RatedV, RatedA, MinDcV, MaxDcV, MaxDcA, MinimumKW, AuxV];
        if (parameters.Any(x => !double.IsFinite(x) || x <= 0) || RatedV > 35000 ||
            MinDcV >= MaxDcV || !double.IsFinite(MaxDcV + MinDcV) || MinimumKW > RatedKW)
            throw new InvalidDataException("请检查额定参数、最小功率和直流电压范围");
        if (Cases is not { Length: <= 1024 }) throw new InvalidDataException("工况不能超过 1024 组");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long values = 0;
        foreach (var condition in Cases)
        {
            if (condition == null || !ids.Add(condition.Id)) throw new InvalidDataException("工况编号缺失或重复");
            condition.Validate(this);
            if (condition.Capture != null) values += (long)condition.Count * condition.Capture.Mapping.Length;
        }
        if (values > 48_000_000) throw new InvalidDataException("单个工程最多保留 4800 万个通道数值，请分批归档");
        if (Cases.GroupBy(c => c.Item).Any(g => g.Sum(c => c.Rules.Length) > 256))
            throw new InvalidDataException("每个项目最多可设置 256 条自定义判据");
    }
}
