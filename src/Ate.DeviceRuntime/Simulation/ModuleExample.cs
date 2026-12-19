using Ate.Devices;
using Ate.Scripts;
using Ate.Visual;
using static Ate.Simulation.SimulationRuntime;

namespace Ate.Simulation;

internal static class ModuleExample
{
    internal static DeviceRole Role(DeviceDomain domain, string id, string transport) =>
        new(id, Driver(domain, "JavaScript"), new(transport));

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
