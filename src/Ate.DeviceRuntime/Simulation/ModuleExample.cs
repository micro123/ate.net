using Ate.Devices;
using Ate.Scripts;
using Ate.Visual;
using static Ate.Simulation.SimulationRuntime;

namespace Ate.Simulation;

internal static class ModuleExample
{
    internal static DeviceRole Role(DeviceDomain domain, string id, string transport) =>
        new(id, Driver(domain, "JavaScript"), new(transport));

    internal static VisualProject Sensors(ResourceLifetime lifetime = ResourceLifetime.Item)
    {
        var basis = new VisualProject("SensorSharing", [])
        {
            FaultStation = "",
            Specs = [new("环境温度", "degC", 20, 30)],
            DeviceRoles = [Role(Temperature, "probe", "uart"), Role(Meter, "dmm", "tcp")]
        };
        var item = new ItemMethod("Sense", "温度与电压采集", [
            new(Temperature.Primitives[0].Block("temp", "probe")),
            new(new("check", BlockKind.Check, "温度", Input:"temp", Unit:"degC", Spec:"环境温度")),
            new(Meter.Primitives[0].Block("voltage", "dmm")),
            new(new("reading", BlockKind.Report, "电压", Input:"voltage", Unit:"V"))],
            [], [new("t", Unit:"degC", Initial:"N.temp"), new("v", Unit:"V", Initial:"N.voltage")], [], [], [], []);
        var env = TestEnvironment.Empty with
        {
            Segmented = lifetime != ResourceLifetime.Run,
            Resources = [new("probe", lifetime), new("dmm", lifetime)]
        };
        return new TestProgram(env, new("测量", [], [ProgramStep.Call("sample", "采集", "Sense")], [], []), [item]).Apply(basis);
    }

    internal static VisualProject OutputBlocks()
    {
        var basis = new VisualProject("OutputBlocks",[])
        {
            FaultStation="", Specs=[new("工作电压","V",4.9,5.1),new("无输出","V",0,0)],
            DeviceRoles=[Role(Source,"supply","tcp"),Role(Load,"load","uart"),Role(Meter,"dmm","tcp")]
        };
        var item=new ItemMethod("Cycle","上电测量与关断复核",[
            new(Source.Primitives[0].Block("setV","supply") with { Value=5 }),
            new(Source.Primitives[1].Block("enable","supply")),
            new(Load.Primitives[0].Block("setI","load") with { Value=1 }),
            new(Load.Primitives[1].Block("apply","load")),
            new(Meter.Primitives[0].Block("read","dmm")),
            new(new("judge",BlockKind.Check,"工作点",Input:"read",Unit:"V",Spec:"工作电压")),
            new(Source.Primitives[2].Block("supplyOff","supply")),
            new(Load.Primitives[2].Block("loadOff","load")),
            new(Meter.Primitives[0].Block("zero","dmm")),
            new(new("verify",BlockKind.Check,"关断复核",Input:"zero",Unit:"V",Spec:"无输出"))
        ],[],[new("v",Unit:"V",Initial:"N.read")],[],[],[],[]);
        item=item.ArrangeDevices("power setV read\ncheck supplyOff zero");
        var env=TestEnvironment.Empty with { Segmented=true,
            Resources=[new("supply",ResourceLifetime.Item),new("load",ResourceLifetime.Item),new("dmm",ResourceLifetime.Item)] };
        return new TestProgram(env,new("分段测试",[],[ProgramStep.Call("cycle","上电测试","Cycle")],[],[]),[item]).Apply(basis);
    }

    internal static VisualProject Panel() => new("DcPanel",
    [
        PanelActions.Make("launch", PanelOperation.Launch),
        PanelActions.Make("locate", PanelOperation.Wait),
        new("target", BlockKind.Constant, "设定电压", Value:5, Unit:"V"),
        PanelActions.Make("enter", PanelOperation.Enter) with { Input = "target" },
        PanelActions.Make("click", PanelOperation.Click),
        PanelActions.Make("ready", PanelOperation.Wait, "ready") with { Title = "等待设定生效" },
        Source.Primitives[0].Block("setV", "supply", input:"target"),
        Source.Primitives[1].Block("powerOn", "supply"),
        Load.Primitives[0].Block("setLoad", "load") with { Value = .5 },
        Load.Primitives[1].Block("loadOn", "load"),
        Meter.Primitives[0].Block("measured", "meter"),
        Meter.Primitives[1].Block("measuredI", "meter"),
        PanelActions.Make("shown", PanelOperation.Read) with { Title = "读取显示电压" },
        PanelActions.Make("shownI", PanelOperation.Read, "current") with { Title = "读取显示电流" },
        PanelActions.Make("reading", PanelOperation.Assert) with { Spec = "面板范围" },
        new Block("delta", BlockKind.Subtract, "显示值减实测值", Input:"shown", Unit:"V") { InputB = "measured" },
        new("compare", BlockKind.Check, "电压显示误差", Input:"delta", Unit:"V", Spec:"电压显示误差"),
        new Block("deltaI", BlockKind.Subtract, "电流显示值减实测值", Input:"shownI", Unit:"A") { InputB = "measuredI" },
        new("compareI", BlockKind.Check, "电流显示误差", Input:"deltaI", Unit:"A", Spec:"电流显示误差"),
        new("displayV", BlockKind.Report, "面板电压", Input:"shown", Unit:"V"),
        new("meterV", BlockKind.Report, "万用表电压", Input:"measured", Unit:"V"),
        new("displayI", BlockKind.Report, "面板电流", Input:"shownI", Unit:"A"),
        new("meterI", BlockKind.Report, "万用表电流", Input:"measuredI", Unit:"A"),
        PanelActions.Make("snapshot", PanelOperation.Screenshot),
        new("shutdown", BlockKind.Cleanup, "安全收尾"),
        Load.Primitives[3].Block("loadOff", "load", "shutdown"),
        Source.Primitives[3].Block("powerOff", "supply", "shutdown")
    ], 4)
    {
        FaultStation = "",
        Template = ReportTemplate.Default with { Title = "直流监视器 · 联合仿真报告", Decimals = 3 },
        DeviceRoles = [Role(Source, "supply", "tcp"), Role(Load, "load", "uart"), Role(Meter, "meter", "uart")],
        Specs = [new("面板范围", "V", 4.9, 5.1), new("电压显示误差", "V", -.05, .05), new("电流显示误差", "A", -.01, .01)]
    };

    internal static VisualProject Create() => new("DcModule",
    [
        new("init", BlockKind.Group, "初始化与供电"),
        Source.Primitives[0].Block("setV", "supply", "init"),
        Source.Primitives[1].Block("powerOn", "supply", "init"),
        Source.Primitives[2].Block("supplyV", "supply", "init"),
        new("checkSupply", BlockKind.Check, "输入电压", "init", "supplyV", Unit:"V", Spec:"输入电压"),
        Load.Primitives[0].Block("initialLoad", "load", "init") with { Value = 0 },
        Load.Primitives[1].Block("loadOn", "load", "init"),
        new("scan", BlockKind.Sweep, "负载扫描", Unit:"A", Values:"0, 0.5, 1"),
        Load.Primitives[0].Block("setI", "load", "scan", "scan"),
        new("settle", BlockKind.Wait, "等待稳定", "scan", Value:10, Unit:"ms"),
        Load.Primitives[2].Block("loadI", "load", "scan"),
        Meter.Primitives[0].Block("voltage", "meter", "scan"),
        Meter.Primitives[1].Block("current", "meter", "scan"),
        new Block("power", BlockKind.Multiply, "计算输出功率", "scan", "voltage", Unit:"W") { InputB = "current" },
        new("checkV", BlockKind.Check, "输出电压", "scan", "voltage", Unit:"V", Spec:"稳压范围"),
        new Block("delta", BlockKind.Subtract, "电流偏差", "scan", "current", Unit:"A") { InputB = "scan" },
        new("checkI", BlockKind.Check, "电流跟踪", "scan", "delta", Unit:"A", Spec:"电流误差"),
        new("watts", BlockKind.Report, "输出功率", "scan", "power", Unit:"W"),
        Temperature.Primitives[0].Block("temperature", "probe"),
        new("checkTemperature", BlockKind.Check, "外壳温度", Input:"temperature", Unit:"degC", Spec:"温度范围"),
        new("shutdown", BlockKind.Cleanup, "安全收尾"),
        Load.Primitives[3].Block("loadOff", "load", "shutdown"),
        Source.Primitives[3].Block("powerOff", "supply", "shutdown")
    ], 3)
    {
        Model = "DC5", FaultStation = "",
        Operator = OperatorPlan.Default with { Caption = "直流模块性能测试 · 仿真", StartLabel = "开始测试" },
        DeviceRoles = [Role(Source, "supply", "tcp"), Role(Load, "load", "uart"), Role(Meter, "meter", "tcp"),
            Role(Temperature, "probe", "uart")],
        Specs = [new("输入电压", "V", 4.98, 5.02), new("稳压范围", "V", 4.95, 5.05),
            new("电流误差", "A", -.01, .01), new("温度范围", "degC", 15, 35)]
    };
}
