using Ate;
using Ate.Visual;

internal static partial class VisualChecks
{
    private static Dictionary<string,double> Qualified(PcsPlan p, string role) =>
        p.Capabilities(role).ToDictionary(f => f.Key,f => f.Relation switch
        {
            "<" => f.Target / 2, ">" => f.Target + 1, _ => f.Target
        });

    private static void CapabilityChecks(string root, PcsPlan p)
    {
        PcsInstrument Meter(string role) => new(role,"Test","CAP-01","CAL",
            p.Session.Date!.Value,p.Session.Date!.Value,.2,10,100,20,.005) { Capabilities=Qualified(p,role) };
        foreach (string role in PcsInstrument.Roles)
        {
            var meter = Meter(role);
            meter.Validate(p);
            Check(!p.InstrumentIssues(meter).Any(),"valid capabilities " + role);
            if (meter.Capabilities!.Count != 0)
                Check(p.InstrumentIssues(meter with { Capabilities=null }).Any(),"unconfirmed " + role);
        }
        var grid = Meter("电网模拟装置");
        var battery = Meter("电池模拟装置");
        grid.Capabilities!["response"] = battery.Capabilities!["response"] = 20;
        Check(p.InstrumentIssues(grid).Single().Contains("响应") && !p.InstrumentIssues(battery).Any(),"strict response difference");
        grid.Capabilities["response"] = 19.9;
        grid.Capabilities["voltageError"] = .76;
        Check(p.InstrumentIssues(grid).Single().Contains("基波"),"inclusive equality disallowed");
        Check((p with {RatedKW = 105}).InstrumentIssues(battery).Single().Contains("额定功率"),"rating changes requirement");
        Check((p with {MaxDcV = 1200}).InstrumentIssues(battery).Single().Contains("最大输出"),"rating changes voltage");
        Reject(() => (grid with { Role="温度计" }).Validate(p));
        Reject(() => (grid with { Capabilities=new() { ["response"]=double.NaN } }).Validate(p));
        Reject(() => (grid with { Capabilities=new() { ["programmable"]=2 } }).Validate(p));
        var temperature = Meter("温度检测设备");
        var r = Measured("surface",40,40,44,45,45,40,40,40,40,0,0);
        var multi = p with { Measurements = [r,r with { Location="测点2" }] };
        Check(multi.InstrumentIssues(temperature).Single().Contains("通道"),"temperature count");
        var draft = p with { Instruments = [..p.Instruments,grid] };
        var project = draft.Create("Capabilities",[34]);
        var package = RunPackage.Open(RunPackage.Publish(root,project));
        var run = VisualRun.Execute(root,package.Visual!,[new("A",p.Session.Serial)],default).GetAwaiter().GetResult();
        var html = File.ReadAllText(Path.Combine(run.Directory,"reports","A","summary.html"));
        Check(html.Contains("最大输出电压") && html.Contains("513 V") && html.Contains("基波电压偏差绝对值") &&
            html.Contains("CAP-01"),"rated instrument report");
    }
}
