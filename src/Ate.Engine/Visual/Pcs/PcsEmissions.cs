using SimpleSharp.TestEngine;

namespace Ate.Visual;

public sealed partial record PcsPlan
{
    private static IEnumerable<PcsMeasureSpec> EmissionMeasures()
    {
        var power = new PcsMeasureField("额定视在功率","kVA",double.Epsilon,Parameter:true);
        var frequency = new PcsMeasureField("频率","MHz",.15,30,Parameter:true);
        var peak = new PcsMeasureField("准峰值","dB(µV)",double.MinValue);
        var avg = new PcsMeasureField("平均值","dB(µV)",double.MinValue);
        var warning = Choice("B2 说明书警告例外","不采用","已核对警告并采用");
        var condition = Choice("报告工况","最低直流电压","最高直流电压","无直流输入");
        var space = Choice("大功率安装环境","未核实或无关","满足表 11 注 a");
        var neutral = Choice("交流接地条件","常规","中性点不接地或高阻接地");
        foreach (bool ac in new[] { true,false })
            yield return new(ac ? "conductedAc" : "conductedDc",53,ac ? "交流端传导" : "直流端传导",
                "按报告的额定视在功率填 kVA，另核适用脚注与全频带覆盖。表 13 未明示中间点变化规律，保留区间比较。",
                [frequency,peak,avg,condition,power,warning,..ac ? new[] {neutral,space} : []],(plan,v) =>
                {
                    if (plan.Category == "A2" || v[5] == 1 && plan.Category != "B2")
                        return [Pending("适用性","核对类别、例外依据或第 55 项保护系统报告")];
                    bool industrial = plan.Category is "A1" or "B1" || v[5] == 1;
                    bool high = v[4] > 75 || ac && v[6] == 1;
                    if (industrial && ac && high && v[7] != 1)
                        return [Pending("表 11","需核对与居住环境的距离或建筑阻隔")];
                    if (ac && v[6] == 1 && !industrial) return [Pending("接地条件","请核对适用表和系统接地条件")];
                    return Conducted(v,ac,industrial,high ? 2 : v[4] <= 20 ? 0 : 1);
                });
        foreach (bool current in new[] { false,true })
        {
            string unit = current ? "dB(µA)" : "dB(µV)";
            yield return new(current ? "signalCurrent" : "signalVoltage",53,current ? "网络或控制端电流" : "网络或控制端电压",
                "有线网络端口与信号或控制端口共模传导，另核适用的线长条件。",
                [frequency,peak with {Unit=unit},avg with {Unit=unit},condition], (p,v) =>
                {
                    if (p.Category == "A2") return [Pending("适用性","核对第 55 项保护系统报告")];
                    bool industrial = p.Category is "A1" or "B1";
                    double drop = (current ? 44 : 0) + (v[0] >= .5 ? 10 : LogSlope(v[0],.15,.5,0,10));
                    return Pair(v,industrial ? 15 : 16,(industrial ? 97 : 84)-drop,(industrial ? 84 : 74)-drop,unit);
                });
        }
        var radio = new PcsMeasureField("频率","MHz",30,1000,Parameter:true);
        var field = new PcsMeasureField("准峰值","dB(µV/m)",double.MinValue);
        var distance = Choice("报告测量距离","10 m 或已归一化至 10 m","3 m");
        var diameter = new PcsMeasureField("检测区域直径","m",double.Epsilon,Parameter:true);
        var height = new PcsMeasureField("检测区域高度","m",double.Epsilon,Parameter:true);
        yield return new("radiated",53,"辐射骚扰","3 m 仅用于符合尺寸条件的设备。超过 10 m 使用报告已归一化的值。",
            [radio,field,condition,distance,diameter,height,power,warning,Choice("第三方无线设施距离","未超过 30 m 或未核","超过 30 m")],
            (p,v) =>
            {
                if (p.Category == "A2" || v[7] == 1 && p.Category != "B2")
                    return [Pending("适用性","核对类别、例外依据或第 55 项保护系统报告")];
                return Radiated(v,p.Category is "A1" or "B1" || v[7] == 1,v[6] > 20 && (v[3] == 1 || v[8] == 1));
            });
        yield return new("protectionConducted",55,"保护系统传导","仅用于 A2 保护系统。按表 11 最低功率档核对。",
            [frequency,peak,avg,condition],(p,v) => p.Category == "A2" ? Conducted(v,true,true,0) :
                [Pending("适用性","需按产品类别核实整机检测")]);
        yield return new("protectionRadiated",55,"保护系统辐射","仅用于 A2 保护系统。按表 17 最低功率档核对。",
            [radio,field,condition,distance,diameter,height],(p,v) => p.Category == "A2" ? Radiated(v,true,false) :
                [Pending("适用性","需按产品类别核实整机检测")]);
        foreach (int item in new[] {54,55})
            yield return new(item == 54 ? "immunity" : "protectionImmunity",item,"抗扰度等级",
                "将报告注明的适用性能判据及符合情况逐项录入。等级、性能判据或受试对象不匹配时复核。",
                [Choice("检测项目","静电放电","射频辐射 80–1000 MHz","射频辐射 1.4–6 GHz","电快速瞬变脉冲群","浪涌","射频传导","工频磁场"),
                 new("报告等级","级",1,10,true),Choice("报告判据","A","B"),Occurred("未满足报告判据")],
                (p,v) =>
                {
                    if ((p.Category == "A2") != (item == 55)) return [Pending("受试对象","核实整机与控制保护系统的适用性")];
                    int level = v[0] switch {2 => 2, 6 => 4, _ => 3};
                    int criterion = v[0] is 1 or 2 or 5 ? 0 : 1;
                    string label = criterion == 0 ? "A" : "B";
                    return [CheckRecord("报告等级",$"至少 {level} 级",v[1],"级",v[1] >= level),
                        v[2] == criterion ? new("性能判据",label,v[3] == 0 ? TestVerdict.Pass : TestVerdict.Fail,
                            Text:v[3] == 0 ? "满足" : "未满足") : Pending("性能判据","需核对判据 " + label)];
                });
    }

    private static double LogSlope(double f, double low, double high, double start, double end) =>
        double.Lerp(start,end,Math.Log(f/low)/Math.Log(high/low));

    private static PcsFinding[] Pair(double[] v, int table, double peak, double mean, string unit = "dB(µV)") =>
        [Limit("准峰值",$"表 {table} ≤ {peak:G8} {unit}",v[1],unit,v[1] <= peak),
         Limit("平均值",$"表 {table} ≤ {mean:G8} {unit}",v[2],unit,v[2] <= mean)];

    private static PcsFinding[] Radiated(double[] v, bool industrial, bool large)
    {
        bool near = v[3] == 1;
        if (near && (v[4] > 1.2 || v[5] > 1.5)) return [Pending("测量距离","设备尺寸超出 3 m 条件")];
        int limit = industrial && large ? 50 : (v[0] <= 230 ? 30 : 37) + (industrial ? 10 : 0);
        if (near) limit += 10;
        return [Limit("准峰值",$"表 {(industrial ? 17 : 18)} ≤ {limit} dB(µV/m)",v[1],"dB(µV/m)",v[1] <= limit)];
    }

    private static PcsFinding[] Conducted(double[] v, bool ac, bool industrial, int power)
    {
        double f = v[0];
        if (!industrial)
        {
            double first = ac ? 66 : 84;
            double peak = f < .5 ? LogSlope(f,.15,.5,first,first-10) : ac && f > 5 ? 60 : first-10;
            return Pair(v,ac ? 12 : 14,peak,peak-10);
        }
        if (ac)
        {
            if (power == 0) return f < .5 ? Pair(v,11,79,66) : Pair(v,11,73,60);
            if (power == 2) return f < .5 ? Pair(v,11,130,120) : f < 5 ? Pair(v,11,125,115) : Pair(v,11,115,105);
            return f < .5 ? Pair(v,11,100,90) : f <= 5 ? Pair(v,11,86,76) :
                Pair(v,11,LogSlope(f,5,30,90,73),LogSlope(f,5,30,80,60));
        }
        (int qp,int av) = (power,f < 5) switch
        {
            (0,true) => (97,84), (0,false) => (89,76),
            (1,true) => (116,106), (1,false) => (106,96),
            (2,true) => (132,122), _ => (122,112)
        };
        (int endQp,int endAv) = (power,f < 5) switch
        {
            (0,_) => (89,76), (1,true) => (106,96), (1,false) => (89,76),
            (2,true) => (122,112), _ => (105,92)
        };
        if (f is .15 or 5 || qp == endQp) return Pair(v,13,qp,av);
        if (f == 30) return Pair(v,13,endQp,endAv);
        static PcsFinding Range(string name, double value, double lower, double upper) =>
            new(name,$"表 13，限值在 {lower}–{upper} dB(µV)，区间内另核频点依据",
                value <= lower ? TestVerdict.Pass : value > upper ? TestVerdict.Fail : TestVerdict.Indeterminate,
                value,"dB(µV)") { Reviewable = value > lower && value <= upper };
        return [Range("准峰值",v[1],endQp,qp),Range("平均值",v[2],endAv,av)];
    }
}
