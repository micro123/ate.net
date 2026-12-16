using SimpleSharp.TestEngine;

namespace Ate.Visual;

public sealed partial record PcsPlan
{
    private static PcsFinding Absent(string name, double value) =>
        new(name, "不应发生", value == 0 ? TestVerdict.Pass : TestVerdict.Fail, Text:value == 0 ? "未发生" : "发生");

    private static IEnumerable<PcsMeasureSpec> MechanicalMeasures()
    {
        yield return new("uv",50,"紫外暴露","户外外壳材料适用性、灯型与试验记录另核。",
            [Choice("光源","碳弧灯","氙弧灯"),Occurred("裂纹或破裂"), Occurred("防护性能降低")],
            (_,v) => [Absent("裂纹或破裂",v[1]),Absent("防护性能降低",v[2])]);
        yield return new("enclosure",51,"外壳和结构","核对正常使用及运输时的外壳和结构变化。",
            [Occurred("变形")],(_,v) => [Absent("变形",v[0])]);
        foreach (bool wall in new[] { true,false })
            yield return new(wall ? "bracket" : "handle",51,wall ? "安装支架" : "搬运把手",
                wall ? "附加载荷和总承载分别取报告值，核对重力是否已计入总量。" : "填写相对自重的载荷倍数，多把手时另核分配方式。",
                [new("载荷上升时间","s"),new("保持","s"),new(wall ? "附加倍数" : "承载倍数","倍"),
                 Occurred("松脱、永久变形或破裂"),..wall ? new PcsMeasureField[] { new("总承载倍数","倍") } : []],(_,v) =>
                [
                    CheckRecord("上升时间",wall ? "5–10 s" : "10 s",v[0],"s",wall ? v[0] is >= 5 and <= 10 : v[0] == 10),
                    CheckRecord("保持时间","1 min",v[1],"s",v[1] == 60),
                    CheckRecord("载荷倍数",wall ? "附加 3 倍" : "4 倍",v[2],"倍",v[2] == (wall ? 3 : 4)),
                    ..wall ? new[] {CheckRecord("总承载","核对 4 倍重力",v[4],"倍",v[4] >= 4)} : [],
                    Absent("松脱、永久变形或破裂",v[3])
                ]);
        yield return new("stability",52,"落地式稳定性","固定安装适用性、方向、施力位置和其他失衡情况另核。",
            [new("设备重力","N",double.Epsilon,Parameter:true),new("倾斜角","°"),new("水平力","N"),Occurred("倾倒")],
            (_,v) =>
            {
                double target = Math.Min(250,v[0]*.2);
                return [CheckRecord("倾斜角","10°",v[1],"°",v[1] == 10),
                    CheckRecord("水平力",$"较小值 {target:G7} N",v[2],"N",Math.Abs(v[2]-target) < 1e-9),Absent("倾倒",v[3])];
            });
    }
}
