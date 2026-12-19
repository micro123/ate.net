using Ate.Devices;
using Ate.Scripts;
using Ate.Visual;
using static Ate.Simulation.ModuleExample;
using static Ate.Simulation.StandardDomains;

namespace Ate.Simulation;

internal static class InstrumentExamples
{
    private static Block Check(string id, string title, string input, string unit, double low, double high) =>
        new(id, BlockKind.Check, title, Input:input, Unit:unit, Low:low, High:high);

    internal static VisualProject Circuit() => new("InstrumentCircuit",
    [
        new("setup", BlockKind.Group, "温控与布线"),
        Thermostat.Primitives[0].Block("setT", "oven", "setup"),
        Thermostat.Primitives[1].Block("startT", "oven", "setup"),
        Contact.Primitives[0].Block("close", "relay", "setup"),
        Matrix.Primitives[0].Block("route", "matrix", "setup"),
        Matrix.Primitives[1].Block("address", "matrix", "setup"),
        Current.Primitives[0].Block("setI", "source", "setup"),
        Current.Primitives[1].Block("enable", "source", "setup"),
        Thermostat.Primitives[2].Block("temperature", "oven"),
        Check("checkT", "温控稳定", "temperature", "degC", 34.5, 35.5),
        Volts.Primitives[0].Block("voltage", "volts"),
        Check("checkV", "负载端电压", "voltage", "V", 4.99, 5.01),
        Amps.Primitives[0].Block("current", "amps"),
        Check("checkI", "注入电流", "current", "A", .49, .51),
        StandardDomains.Power.Primitives[0].Block("power", "power"),
        Check("checkW", "负载功率", "power", "W", 2.49, 2.51),
        Scope.Primitives[0].Block("wave", "scope"),
        new("rms", BlockKind.Rms, "波形有效值", Input:"wave", Unit:"V"),
        Check("checkRms", "有效值范围", "rms", "V", 4.99, 5.01),
        new("ripple", BlockKind.Span, "纹波峰峰值", Input:"wave", Unit:"V"),
        Check("checkRipple", "允许纹波", "ripple", "V", .039, .041),
        new("shutdown", BlockKind.Cleanup, "断流、断开并停控"),
        Current.Primitives[3].Block("off", "source", "shutdown"),
        Matrix.Primitives[2].Block("openMatrix", "matrix", "shutdown"),
        Contact.Primitives[2].Block("openRelay", "relay", "shutdown"),
        Thermostat.Primitives[3].Block("stopT", "oven", "shutdown")
    ], 4)
    {
        FaultStation = "",
        Operator = OperatorPlan.Default with { Caption = "10 Ω 电阻 · 电流与纹波测试", StartLabel = "启动测试" },
        DeviceRoles =
        [
            Role(Current, "source", "tcp"), Role(Contact, "relay", "uart"), Role(Matrix, "matrix", "tcp"),
            Role(Volts, "volts", "uart"), Role(Amps, "amps", "tcp"), Role(StandardDomains.Power, "power", "uart"),
            Role(Scope, "scope", "tcp"), Role(Thermostat, "oven", "uart")
        ]
    };

    internal static VisualProject Frames() => new("ProtocolCheck",
    [
        FrameDomains.Rtu.Primitives[0].Block("rtu", "busRtu"),
        FrameDomains.Tcp.Primitives[0].Block("tcp", "busTcp"),
        new Block("delta", BlockKind.Subtract, "两个寄存器首值之差", Input:"tcp", Unit:"count") { InputB = "rtu" },
        Check("checkRegister", "首寄存器", "rtu", "count", 1000, 1000),
        Check("checkDelta", "RTU 与 TCP 一致", "delta", "count", 0, 0),
        FrameDomains.Can.Primitives[0].Block("frame", "can"),
        Check("checkFrame", "CAN 数据字节", "frame", "count", 128, 128),
        FrameDomains.Sensor.Primitives[0].Block("sensor", "sensor"),
        Check("checkSensor", "自定义传感器", "sensor", "V", 2.59, 2.61)
    ], 4)
    {
        FaultStation = "",
        Operator = OperatorPlan.Default with { Caption = "多协议帧校验 · 仿真", StartLabel = "读取并核验" },
        DeviceRoles = [Role(FrameDomains.Rtu, "busRtu", "uart"), Role(FrameDomains.Tcp, "busTcp", "tcp"),
            Role(FrameDomains.Can, "can", "memory"), Role(FrameDomains.Sensor, "sensor", "uart")]
    };
}
