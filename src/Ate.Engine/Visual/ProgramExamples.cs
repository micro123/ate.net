namespace Ate.Visual;

public static class ProgramExamples
{
    public static VisualProject DcModule()
    {
        var basis=new VisualProject("DC5_Program",[])
        {
            Devices=[
                new("source","电源","CH1",SimDriver.Command("电源"),Port:"VIN",Resource:"PS"),
                new("load","负载","CH1",SimDriver.Command("负载"),Port:"LOAD",Resource:"LD-{station}"),
                new("meter","电压表","CH1",SimDriver.Command("电压表"),Port:"VOUT",Resource:"VM-{station}")
            ],
            Specs=[new("输出电压","V",4.90,5.10)]
        };
        var method=new ItemMethod("Voltage","测量输出电压",[
            new(new("load",BlockKind.Load,"设置负载",Unit:"A",Device:"load"),"I.current"),
            new(new("samples",BlockKind.Repeat,"采集三次",Value:3)),
            new(new("read",BlockKind.Read,"读取电压","samples",Unit:"V",Device:"meter")),
            new(new("sum",BlockKind.Note,"累加采样","samples"),"N.read","L.total",ValueUpdate.Add),
            new(new("mean",BlockKind.Constant,"计算均值",Unit:"V"),"L.total / 3"),
            new(new("record",BlockKind.Report,"记录电压",Input:"mean",Unit:"V")),
            new(new("judge",BlockKind.Check,"输出电压",Input:"mean",Unit:"V",Spec:"输出电压")),
            new(new("count",BlockKind.Note,"有效测量次数"),"1","G.count",ValueUpdate.Add)
        ],[new("current",Unit:"A",Initial:"0.1",Min:0,Max:2)],
            [new("voltage",Unit:"V",Initial:"N.mean")],[new("total",Unit:"V",Initial:"0")],
            [],["G.count"],["log 本次测量结束"]);
        var environment=new TestEnvironment(
            [new("rated",Unit:"V",Initial:"5",Access:ValueAccess.Constant),
             new("count",Initial:"0",Writable:true),new("bench","text",Initial:"\"DC-02\"",Access:ValueAccess.ReadOnly)],
            [new("maximum",Unit:"V",Initial:"0"),new("serialCopy","text",Initial:"S.serial",Access:ValueAccess.ReadOnly)],
            [new("source",ResourceLifetime.Shared,5,IsolatedWiring:true),new("load",ResourceLifetime.Run),new("meter",ResourceLifetime.Operation)],
            ["check source","log 环境就绪"],["log 公共资源异常"],["reset source","log 环境退出"],
            [new("额定值有效","G.rated > 0",true)]);
        ProgramStep Deviation(string id)=>new(new(id+"Diff",BlockKind.Note,"更新工位最大偏差"),
            $"R.{id}.voltage > G.rated ? R.{id}.voltage - G.rated : G.rated - R.{id}.voltage","S.maximum",ValueUpdate.Max);
        return new TestProgram(environment,new("出厂测试",
            [new(new("power",BlockKind.Supply,"公共电源",Value:5,Unit:"V",Device:"source"))],
            [ProgramStep.Call("light","轻载","Voltage"),Deviation("light"),
             ProgramStep.Call("full","满载","Voltage",new(){["current"]="1"}),Deviation("full")],
            [new("fault",BlockKind.Note,"保存异常现场")],
            [new("off",BlockKind.Load,"卸除本站负载",Unit:"A",Device:"load")]),[method]).Apply(basis);
    }
}
