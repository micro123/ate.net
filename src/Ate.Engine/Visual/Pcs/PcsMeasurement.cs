using System.Text.Json.Serialization;
using SimpleSharp.TestEngine;

namespace Ate.Visual;

public sealed record PcsMeasurement(string Code, string Location, string Reference, double[] Values)
{
    internal PcsMeasureSpec Spec => Code != null && PcsPlan.Measures.TryGetValue(Code,out var spec) ? spec :
        throw new InvalidDataException("未知的专项读数类型");

    internal void Validate()
    {
        var fields = Spec.Fields;
        if (!PcsSession.Valid(Location,64) || string.IsNullOrWhiteSpace(Location) ||
            !PcsSession.Valid(Reference) || string.IsNullOrWhiteSpace(Reference) || Values?.Length != fields.Length)
            throw new InvalidDataException("请填写测点、专项报告编号和全部读数");
        for (int i = 0; i < fields.Length; ++i)
        {
            var f = fields[i];
            double value = Values[i];
            if (!double.IsFinite(value) || value < f.Min || value > f.Max || f.Integer && !double.IsInteger(value))
                throw new InvalidDataException(f.Label + " 超出范围或格式错误");
        }
    }

    internal PcsFinding[] Read(PcsPlan plan)
    {
        Validate();
        return Spec.Evaluate(plan,Values).Select(f =>
            f with { Name = $"{Location} · {Spec.Label} · {f.Name}" }).ToArray();
    }
}

internal sealed record PcsMeasureField(string Name, string Unit = "", double Min = 0,
    double Max = double.MaxValue, bool Integer = false, bool Parameter = false, string[]? Choices = null)
{
    internal string Label => Unit.Length == 0 ? Name : $"{Name} ({Unit})";
}

internal sealed record PcsMeasureSpec(string Code, int Item, string Label, string Hint, PcsMeasureField[] Fields,
    Func<PcsPlan,double[],PcsFinding[]> Evaluate);

public sealed partial record PcsPlan
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PcsMeasurement[]? Measurements { get; init; }

    internal static readonly IReadOnlyDictionary<string,PcsMeasureSpec> Measures =
        ElectricalMeasures().Concat(WithstandMeasures()).Concat(ThermalMeasures()).Concat(MechanicalMeasures())
            .Concat(EmissionMeasures()).ToDictionary(s => s.Code);

    internal IEnumerable<PcsMeasurement> MeasurementsFor(int item) =>
        (Measurements ?? []).Where(reading => reading.Spec.Item == item);

    private void ValidateMeasurements()
    {
        if (Measurements == null) return;
        if (Measurements.Length > 4096) throw new InvalidDataException("单个工程最多 4096 个专项读数测点");
        var used = new HashSet<(string,string)>();
        foreach (var row in Measurements)
        {
            if (row == null || !used.Add((row.Code,row.Location)))
                throw new InvalidDataException("专项读数缺失或同类测点重名");
            row.Validate();
        }
    }

    private static PcsFinding CheckRecord(string name, string rule, double value, string unit, bool matches) =>
        new(name,rule,matches ? TestVerdict.NotEvaluated : TestVerdict.Indeterminate,value,unit);

    private static PcsFinding Alternative(string name, string rule, double value, string unit, bool matches) =>
        new(name,rule,matches ? TestVerdict.Pass : TestVerdict.Indeterminate,value,unit) { Reviewable = !matches };

    private static IEnumerable<PcsMeasureSpec> ElectricalMeasures()
    {
        yield return new("ip",2,"外壳防护","按报告的两位特征数字分开录入。户内 IP20，户外 IP54。特殊标记请核对原报告。",
            [new("第一位","",0,6,true),new("第二位","",0,9,true)], (p,v) =>
            [
                Limit("固体防护",p.Outdoor ? "≥ 5" : "≥ 2",v[0],"",v[0] >= (p.Outdoor ? 5 : 2)),
                p.Outdoor && v[1] > 6 ? External("防水","核对报告是否覆盖户外 IP54 防水条件") :
                    Limit("防水",p.Outdoor ? "≥ 4" : "≥ 0",v[1],"",!p.Outdoor || v[1] >= 4)
            ]);
        foreach (bool clearance in new[] { true,false })
            yield return new(clearance ? "clearance" : "creepage",37,clearance ? "电气间隙" : "爬电距离",
                "填入专项报告依据附录 C 确定的适用最小值。绝缘类型、海拔修正和替代条件须复核。",
                [new("报告最小要求","mm",double.Epsilon,Parameter:true),new("实测","mm")], (_,v) =>
                [Alternative("距离",$"≥ {v[0]:G} mm，偏低时核对替代条件",v[1],"mm",v[1] >= v[0])]);
        foreach (bool normalized in new[] { false,true })
        {
            string unit = normalized ? "Ω/V" : "MΩ";
            yield return new(normalized ? "insulationA2" : "insulation",38,normalized ? "A2 绝缘电阻比值" : "绝缘电阻（除 A2）",
                "按报告中被测电路的工作电压与记录条件核对。A2 使用报告给出的单位电压电阻。",
                [new("Ui","V",double.Epsilon,Parameter:true),new("报告试验电压","V"),new("保持","s"),new("绝缘电阻",unit)], (p,v) =>
                {
                    double expected = v[0] switch { <= 60 => 250, <= 250 => 500, <= 1000 => 1000, _ => 2500 };
                    double minimum = normalized ? 1000 : 1;
                    return [
                        CheckRecord("试验电压",$"表 5 与表 10 规定值 {expected} V",v[1],"V",v[1] == expected),
                        CheckRecord("持续时间","核对 1 min",v[2],"s",v[2] >= 60),
                        normalized != (p.Category == "A2") ? Pending("绝缘电阻","请按接入类别选择单位") :
                            Limit("电阻下限",$"≥ {minimum} {unit}",v[3],unit,v[3] >= minimum)
                    ];
                });
        }
        yield return new("bond",41,"保护连接","填入保护连接试验记录的最大连接电阻，通流条件和耐受情况另行核实。",
            [new("电阻","Ω")], (_,v) => [Limit("连接电阻","≤ 0.1 Ω",v[0],"Ω",v[0] <= .1)]);
        foreach (bool ac in new[] { true,false })
        {
            double max = ac ? 3.5 : 10;
            yield return new(ac ? "touchAc" : "touchDc",42,ac ? "交流接触电流" : "直流接触电流",
                "两方向最大值超过门槛时，复核保护措施与警示标志。",
                [new("放电最大值","mA"),new("充电最大值","mA")], (_,v) =>
                [Alternative("较大值",$"超过 {max:G} mA 时复核保护措施和标识",v.Max(),"mA",v.Max() <= max)]);
        }
        yield return new("residual",43,"残余能量","录入专项报告中的两个首次低于阈值的时间。任一在 5 s 内，或另核标注情况。",
            [new("低于 60 V 的时间","s"),new("低于 20 J 的时间","s")], (_,v) =>
            [Alternative("较早时间","≤ 5 s 或另核标志",v.Min(),"s",v.Min() <= 5)]);
        yield return new("barrier",49,"直接接触防护","填写报告中外壳或挡板的第一位特征数字，工具开启要求另核。",
            [new("第一位","",0,6,true)], (_,v) => [Limit("接触防护","不低于 IP2X",v[0],"",v[0] >= 2)]);
    }
}
