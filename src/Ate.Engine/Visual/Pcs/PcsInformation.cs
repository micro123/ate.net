namespace Ate.Visual;

public sealed partial record PcsPlan
{
    // Sections 8.2–8.5 are evidence checks. Their editable windows describe the input, not acceptance limits.
    private IEnumerable<PcsCase> InformationCases(int item)
    {
        string[] modes = item switch
        {
            4 => ["极性反接","相序错误","直流过压放电","直流过压充电","直流欠压放电","直流欠压充电",
                "交流过流放电","交流过流充电","直流过流放电","直流过流充电","过温","通信故障","冷却故障"],
            5 => ["正极绝缘","负极绝缘"],
            6 => ["通信指令"], 7 => ["遥测信息"], 8 => ["统计查询"], _ => ["显示与存储"]
        };
        foreach (string mode in modes)
            yield return new("", item, mode, item == 5 ? MaxDcV : 0, item == 6 ? 20 : item == 7 ? 30 : 0, 10000, 100, []);
    }

    private static string? ActionChannel(string mode) => mode switch
    {
        "过温" => "Temp", _ when mode.StartsWith("直流过流") => "Idc",
        _ when mode.StartsWith("交流过流") => "Iac",
        _ when mode.StartsWith("直流过压") || mode.StartsWith("直流欠压") => "Vdc", _ => null
    };

    private Dictionary<string,double[]> InformationSignals(PcsCase c)
    {
        double[] Signal(Func<double,double> value) => Samples(c, t => value(t / c.DurationMs));
        double[] Fixed(double v) => Signal(_ => v);
        switch (c.Item)
        {
            case 4:
            {
                var signals = new Dictionary<string,double[]>
                {
                    ["Fault"] = Signal(t => t is >= .2 and < .7 ? 1 : 0),
                    ["Alarm"] = Signal(t => t is >= .22 and < .75 ? 21 : 0),
                    ["Trip"] = Signal(t => t is >= .24 and < .75 ? 1 : 0),
                    ["Run"] = Signal(t => t is >= .24 and < .8 ? 0 : 1)
                };
                if (ActionChannel(c.Mode) is { } name)
                    signals[name] = Fixed(name switch
                    {
                        "Idc" => MaxDcA, "Iac" => RatedA, "Temp" => 65,
                        _ => c.Mode.Contains("过") ? MaxDcV : MinDcV
                    });
                return signals;
            }
            case 5:
                return new()
                {
                    ["Riso"] = Signal(t => MaxDcV / 30 * (t < .25 ? 2 : .9)), ["Rlimit"] = Fixed(MaxDcV / 30),
                    ["Alarm"] = Signal(t => t < .26 ? 0 : 12), ["Run"] = Signal(t => t < .27 ? 1 : 0)
                };
            case 6:
                return new()
                {
                    ["CmdRun"] = Signal(t => t is >= .1 and < .8 ? 1 : 0),
                    ["Run"] = Signal(t => t is >= .12 and < .82 ? 1 : 0),
                    ["Pset"] = Signal(t => t is >= .3 and < .8 ? .2 * RatedKW : 0),
                    ["Pac"] = Signal(t => t is >= .32 and < .82 ? .2 * RatedKW : 0)
                };
            case 7:
                return new()
                {
                    ["Vdc"] = Fixed(MaxDcV), ["Idc"] = Fixed(.31 * RatedKW * 1000 / MaxDcV), ["Pdc"] = Fixed(.31 * RatedKW),
                    ["Vac"] = Fixed(RatedV), ["Iac"] = Fixed(.3 * RatedA), ["F"] = Fixed(50), ["Pac"] = Fixed(.3 * RatedKW),
                    ["Battery"] = Fixed(1), ["BmsLink"] = Fixed(1), ["MonitorLink"] = Fixed(1)
                };
            case 8: return new() { ["FaultCount"] = Fixed(3), ["Echarge"] = Fixed(20), ["Edischarge"] = Fixed(19) };
            default: return new() { ["EventCount"] = Fixed(10), ["StoredDays"] = Fixed(180) };
        }
    }

    internal void AnalyzeInformation(List<PcsFinding> report, PcsSeries series)
    {
        var c = series.Condition;
        string Label(string key) => c.Id + " " + key;
        double[] Data(string key) => series.Channel(key);
        void ReadAt(string name, string column, int i, string rule) =>
            report.Add(Metric(Label(name), rule, Data(column)[i], PcsCapture.Channels[column]));
        void Span(string name, int start, int end) =>
            report.Add(Metric(Label(name),"按同步记录的首次状态变化计算",(end - start)*c.PeriodMs,"ms"));
        int Find(int start, int end, Func<int,bool> predicate, string message)
        {
            for (int i = start; i < end; i++) if (predicate(i)) return i;
            throw new InvalidDataException(message);
        }
        int Edge(string key, int start, int end, int value) => Find(Math.Max(1,start), end,
            i => Data(key)[i-1] != value && Data(key)[i] == value, $"缺少 {key} 切换到 {value} 的记录");
        int n = c.Count;
        foreach (string key in new[] { "Fault","Trip","Run","CmdRun","BmsLink","MonitorLink" })
            if (series.Columns.TryGetValue(key,out var states) && states.Any(x => x is not (0 or 1)))
                throw new InvalidDataException(key + " 状态需换算为 0 或 1");
        if (series.Columns.TryGetValue("Alarm",out var codes) && codes.Any(x => x < 0 || !double.IsInteger(x)))
            throw new InvalidDataException("报警码请使用非负整数，0 表示无报警");
        switch (c.Item)
        {
            case 4:
            {
                int at = Edge("Fault",1,n,1);
                if (Data("Alarm")[at-1] != 0 || Data("Trip")[at-1] != 0)
                    throw new InvalidDataException("故障前已有告警或异常状态");
                int clear = Array.IndexOf(Data("Fault"), 0d, at);
                int end = clear < 0 ? n : clear;
                int alarm = Find(at,end,i => Data("Alarm")[i] > 0, "故障区间未找到相应报警");
                int trip = Find(alarm,end,i => Data("Trip")[i] == 1, "报警后未找到异常或保护状态");
                ReadAt("报警码","Alarm",alarm,"7.4.1 首次非零代码，须核对含义");
                Span("报警延迟",at,alarm);
                Span("保护延迟",at,trip);
                ReadAt("动作时运行状态","Run",trip,"7.4.2 运行状态回读");
                if (ActionChannel(c.Mode) is { } channel) ReadAt("动作值",channel,trip,"首次异常运行或保护时刻");
                if (c.Mode is "极性反接" or "相序错误" || c.Mode.StartsWith("直流过压") || c.Mode.StartsWith("直流欠压"))
                {
                    if (clear < 0) throw new InvalidDataException("缺少恢复区间");
                    int reset = Find(clear,n,i => Data("Alarm")[i] == 0 && Data("Trip")[i] == 0 && Data("Run")[i] == 1,
                        "未找到复位后正常运行状态");
                    Span("恢复用时",clear,reset);
                }
                break;
            }
            case 5:
            {
                if (Data("Riso").Any(r => r < 0) || Data("Rlimit").Any(r => r <= 0))
                    throw new InvalidDataException("请核对绝缘电阻与实际保护设定");
                int low = Find(0,n,i => Data("Riso")[i] < Data("Rlimit")[i], "无低于实际保护设定的记录");
                int end = Array.FindIndex(Data("Riso"),low,r => r >= Data("Rlimit")[low]);
                if (Data("Rlimit").Any(r => r != Data("Rlimit")[low])) throw new InvalidDataException("保护设定在窗口内发生变化");
                int alarm = Find(low,end < 0 ? n : end,i => Data("Alarm")[i] > 0, "低于保护值时未找到报警");
                int stopped = Find(alarm,end < 0 ? n : end,i => Data("Run")[i] == 0, "未找到报警且停止运行的记录");
                ReadAt("绝缘保护设定","Rlimit",low,"7.5.2 以设备实际设定为准");
                ReadAt("实测绝缘电阻","Riso",alarm,"8.3 报警时读数");
                ReadAt("绝缘报警码","Alarm",alarm,"7.5.2");
                Span("低阻至停机",low,stopped);
                break;
            }
            case 6:
            {
                int start = Edge("CmdRun",1,n,1), stop = Edge("CmdRun",start+1,n,0);
                int running = Edge("Run",start,stop,1), idle = Edge("Run",stop,n,0);
                Span("启动响应",start,running);
                Span("停机响应",stop,idle);
                int power = Find(running,stop,i => Math.Abs(Math.Abs(Data("Pset")[i]) - RatedKW * .2) <= RatedKW * 1e-9,
                    "未找到 20% Pn 指令");
                double target = Data("Pset")[power], initial = Data("Pac")[power-1];
                int response = Find(power,stop,i => (target-initial)*(Data("Pac")[i]-initial) > 0,"未找到与功率指令同向的响应");
                Span("功率首次响应",power,response);
                ReadAt("功率指令","Pset",power,"8.4 目标幅值 20% Pn");
                ReadAt("功率回读","Pac",stop-1,"停机指令前最后一点，另核控制精度");
                break;
            }
            case 7:
                foreach (string key in Channels(7))
                    if (key is "Battery" or "BmsLink" or "MonitorLink") ReadAt(key,key,n-1,"7.7 状态末值");
                    else report.Add(Metric(Label(key),"8.4 遥测记录均值",PcsSeries.Mean(Data(key)),PcsCapture.Channels[key]));
                report.Add(Metric(Label("运行功率"),"8.4 核对 30% Pn 工况",100 * PcsSeries.Mean(Data("Pac")) / RatedKW,"%"));
                break;
            case 8 or 9:
                foreach (string key in Channels(c.Item))
                {
                    double value = Data(key)[^1];
                    if (value < 0 || key.EndsWith("Count") && !double.IsInteger(value))
                        throw new InvalidDataException($"{key} 查询值无效");
                    if (key == "StoredDays") report.Add(Limit(Label("本地存储能力"),"7.9.2 技术资料或查询值 ≥ 180 天",value,"d",value >= 180));
                    else ReadAt(key,key,n-1,"8.5 核对设备统计查询值");
                }
                break;
        }
    }
}
