namespace Ate.Visual;

public sealed partial record PcsPlan
{
    // GB/T 34120 tables 6/7 and GB/T 34133 tables 11/12. Read back an existing report only.
    private static readonly (int SystemV,int[] Power,int[] Impulse)[] WithstandTable =
    [
        (50,   [1250,1770,2500,3540],       [500,800,800,1500]),
        (100,  [1300,1840,1600,3680],       [800,1500,1500,2500]),
        (150,  [1350,1910,2700,3820],       [1500,2500,2500,4000]),
        (300,  [1500,2120,3000,4240],       [2500,4000,4000,6000]),
        (600,  [1800,2550,3600,5090],       [4000,6000,6000,8000]),
        (1000, [2200,3110,4400,6220],       [6000,8000,8000,12000]),
        (3600, [10000,14150,16000,22650],   [16000,20000,20000,40000]),
        (7200, [20000,28300,32000,45300],   [29000,40000,40000,60000]),
        (12000,[28000,39600,44800,63350],   [42500,60000,60000,75000]),
        (17500,[38000,53700,60800,85900],   [55000,75000,75000,95000]),
        (24000,[50000,70700,80000,113100],  [75000,95000,95000,125000]),
        (36000,[70000,99000,112000,158400], [95000,125000,125000,145000])
    ];

    private static IEnumerable<PcsMeasureSpec> WithstandMeasures()
    {
        string[] test = ["基本 · 交流","基本 · 直流","双重或加强 · 交流","双重或加强 · 直流"];
        string[] port = ["直流端 · 基本或附加","直流端 · 加强","交流端 · 基本或附加","交流端 · 加强"];
        var breakdown = new PcsMeasureField("发生击穿或破坏性放电","",0,1,true,Choices:["否","是"]);
        for (int i = 0; i < 4; i++)
        {
            int column = i;
            yield return new("powerFrequency" + column,39,test[i],
                "按报告选择试验电压类型，系统电压用交流有效值。出厂检验按基本栏，直流记录另核试验路径。",
                [new("系统电压","V",double.Epsilon,Parameter:true),new("报告试验电压","V"),new("持续时间","s"),breakdown],
                (p,v) =>
                {
                    int index = p.Factory ? column % 2 : column;
                    int seconds = p.Factory ? 1 : 60;
                    var row = WithstandTable.FirstOrDefault(t => t.SystemV == Math.Max(50,v[0]));
                    var voltage = row.Power == null ? Pending("电压分档","未列明的系统电压，核对报告的选档依据") :
                        row.SystemV == 100 && index == 2 ? CheckRecord("试验电压","两表列值 1600 V，须另核该分档",v[1],"V",false) :
                        CheckRecord("试验电压",$"表 6 / 表 11，{row.Power[index]} V",v[1],"V",v[1] == row.Power[index]);
                    return [voltage,CheckRecord("保持时间",$"记录应为 {seconds} s",v[2],"s",v[2] == seconds),
                        Limit("破坏性放电","不得击穿或发生破坏性放电",v[3],"",v[3] == 0)];
                });
            yield return new("impulse" + column,40,port[i],
                "按报告选择端口与绝缘类别。直流端系统电压按表中直流档填报，交流端填有效值。另核波形与测点。",
                [new("系统电压","V",double.Epsilon,Parameter:true),new("报告试验电压","V"),
                    new("正极性次数","次",Integer:true),new("负极性次数","次",Integer:true),new("最小间隔","s"),breakdown],
                (_,v) =>
                {
                    bool dc = column < 2;
                    var row = WithstandTable.FirstOrDefault(t => t.SystemV * (dc ? 1.5 : 1) == v[0]);
                    var voltage = row.Impulse == null ? dc ? External("直流分档","核对直流端口的插值依据") :
                        Pending("交流分档","交流端不可插值，请核对选档") :
                        CheckRecord("试验电压",$"表 7 / 表 12，{row.Impulse[column]} V",v[1],"V",v[1] == row.Impulse[column]);
                    return [voltage,CheckRecord("正极性","3 次",v[2],"次",v[2] == 3),
                        CheckRecord("负极性","3 次",v[3],"次",v[3] == 3),
                        CheckRecord("最小间隔","≥ 30 s",v[4],"s",v[4] >= 30),
                        Limit("破坏性放电","不得击穿或发生破坏性放电",v[5],"",v[5] == 0)];
                });
        }
    }
}
