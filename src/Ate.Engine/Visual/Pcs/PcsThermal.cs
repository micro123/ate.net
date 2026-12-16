namespace Ate.Visual;

public sealed partial record PcsPlan
{
    private static PcsMeasureField Choice(string name, params string[] choices) =>
        new(name,"",0,choices.Length - 1,true,true,choices);

    private static PcsMeasureField Occurred(string name) => new(name,"",0,1,true,Choices:["否","是"]);
    private static PcsMeasureField Degrees(string name, bool parameter = false) =>
        new(name,"°C",-273.15,Parameter:parameter);

    private static IEnumerable<PcsMeasureSpec> ThermalMeasures()
    {
        PcsMeasureSpec Temperature(string code, string title, PcsMeasureField[] fields, Func<double[],double> maximum) =>
            new(code,44,title,"输入两方向末三次半小时读数及各自环境温度。选择适用限值，另核部件标注与材料要求。",
            [
                Degrees("满功率最高环境",true),
                Degrees("放电环境"),Degrees("放电倒数第三次"),Degrees("放电倒数第二次"),Degrees("放电末次"),
                Degrees("充电环境"),Degrees("充电倒数第三次"),Degrees("充电倒数第二次"),Degrees("充电末次"),
                ..fields
            ], (_,v) =>
            {
                static double Spread(double[] points) => points.Max() - points.Min();
                double a = Spread(v[2..5]), b = Spread(v[6..9]);
                double discharge = v[4] + (v[0] - v[1]), charge = v[8] + (v[0] - v[5]);
                double hottest = Math.Max(discharge,charge);
                double bound = maximum(v);
                return [
                    CheckRecord("放电热稳定","末三次极差 ≤ 1 °C，复核时间间隔",a,"°C",a <= 1),
                    CheckRecord("充电热稳定","末三次极差 ≤ 1 °C，复核时间间隔",b,"°C",b <= 1),
                    Metric("放电修正值","末次温度 + 环境温差",discharge,"°C"),
                    Metric("充电修正值","末次温度 + 环境温差",charge,"°C"),
                    a > 1 || b > 1 ? Pending("较高温度","热稳定需复核") :
                        Limit("较高温度",$"≤ {bound:G} °C",hottest,"°C",hottest <= bound)
                ];
            });

        yield return Temperature("part","部件标注限值",[Degrees("部件适用上限",true)], v => v[9]);
        yield return Temperature("winding","磁性元件绝缘系统",
            [Choice("绝缘等级","A (105)","E (120)","B (130)","F (155)","H (180)","N (200)","R (220)","S (240)"),
             Choice("测温方法","热电偶","电阻变化")],
             v => new int[] {90,105,110,130,155,165,180,195}[(int)v[9]] + 10 * v[10]);
        yield return Temperature("surface","接触表面",
            [Choice("接触位置","持续操作","短时操作","偶尔接触外壳"),Choice("表面材料","金属","玻璃","塑料或橡胶")],
            v => new int[] {55,65,70,65,75,80,70,80,85}[(int)(v[9]*3+v[10])]);
        yield return Temperature("material","指定材料与部件",
            [Choice("适用条件","橡胶或热塑绝缘导体","酚醛合成材料","标识与功能均符合表 10 注的发热表面")],
            v => new int[] {75,165,100}[(int)v[9]]);

        foreach (bool cold in new[] { true,false })
        {
            int store = cold ? -40 : 70, operate = cold ? -20 : 40;
            yield return new(cold ? "cold" : "hot",cold ? 45 : 46,cold ? "低温报告" : "高温报告",
                "核对报告设定值、实际时长和记录周期。启机、额定功率、运行状态和报警另核。",
                [Degrees("贮存设定"),new("贮存时间","h"),Degrees("运行设定"),new("最大变温速率","°C/min"),
                 new("恢复保持","h"),new("放电额定运行","h"),new("充电额定运行","h"),new("最大记录周期","s",double.Epsilon)],
                (_,v) => [
                    CheckRecord("贮存温度",$"核对 {store} °C",v[0],"°C",v[0] == store),
                    CheckRecord("贮存时间","16 h",v[1],"h",v[1] == 16),
                    CheckRecord("运行温度",$"核对 {operate} °C",v[2],"°C",v[2] == operate),
                    CheckRecord("最大变温速率","≤ 1 °C/min",v[3],"°C/min",v[3] is > 0 and <= 1),
                    CheckRecord("保持时间","2 h",v[4],"h",v[4] == 2),
                    CheckRecord("双向较短运行时间","至少 2 h，短时中止须另核原因",Math.Min(v[5],v[6]),"h",Math.Min(v[5],v[6]) >= 2),
                    CheckRecord("记录周期","≤ 60 s",v[7],"s",v[7] <= 60)
                ]);
        }

        foreach (bool steady in new[] { true,false })
            yield return new(steady ? "damp" : "cyclic",47,steady ? "恒定湿热" : "交变湿热",
                "核对报告注明的环境数据及恢复后绝缘结果。试验电压依据、功能复查与两种湿热覆盖另核。",
                [new("湿热时间","h"),new("恢复时间","h"),new("恢复后绝缘电阻","MΩ"),
                 Degrees(steady ? "温度" : "高温设定"), ..steady ? new PcsMeasureField[] { new("相对湿度","%",0,100) } : []],
                (_,v) => [
                    CheckRecord("湿热时间","48 h",v[0],"h",v[0] == 48),
                    CheckRecord("恢复时间","2 h",v[1],"h",v[1] == 2),
                    Limit("恢复后绝缘电阻","≥ 0.5 MΩ",v[2],"MΩ",v[2] >= .5),
                    CheckRecord("温度",steady ? "40 ± 2 °C" : "40 °C",v[3],"°C",Math.Abs(v[3]-40) <= (steady ? 2 : 0)),
                    ..steady ? new[] {CheckRecord("相对湿度","93 ± 3 %",v[4],"%",v[4] is >= 90 and <= 96)} : []
                ]);
        yield return new("salt",48,"盐雾记录","按海洋性气候适用性复核。每轮温湿度及内部部件状态另核。",
            [new("每轮喷洒","h"),new("每轮湿热","h"),new("循环次数","次",Integer:true),new("大气贮存","d"),
             new("室温恢复","h"),Occurred("外壳脱落或锈蚀")], (_,v) =>
            [
                CheckRecord("喷洒","2 h",v[0],"h",v[0] == 2),CheckRecord("湿热","22 h",v[1],"h",v[1] == 22),
                CheckRecord("循环","4 次",v[2],"次",v[2] == 4),CheckRecord("贮存","3 d",v[3],"d",v[3] == 3),
                CheckRecord("恢复","2 h",v[4],"h",v[4] == 2),
                Absent("外壳脱落或锈蚀",v[5])
            ]);
    }
}
