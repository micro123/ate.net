using Ate.Devices;
using Ate.DeviceSdk;
using Ate.Instruments;
using Ate.Power;
using SimpleSharp.TestEngine;

namespace Ate.Simulation;

internal static class SimulatorLeases
{
    internal static Func<DeviceDriver, SimulationLink, DeviceLeaseCapabilities?> Simulator(DeviceLeaseCapabilities grant)
    {
        grant.Validate();
        return (driver, link) => link.Model == null && driver == SimulationRuntime.Driver(driver.Domain, driver.Language) ? grant : null;
    }
}

internal static class StandardDomains
{
    private static DeviceDomain Scpi(string title, string template, InstrumentExtension extension, DevicePrimitive[] primitives,
        string? stop = null, string? verify = null, string flag = "enabled")
    {
        async Task Safe(string role, TestStepContext context, CancellationToken token)
        {
            await context.DeviceAsync(role, stop!, cancellationToken:token);
            var state = await context.DeviceAsync(role, verify!, cancellationToken:token);
            if (state[flag].Boolean || state.TryGetValue("current", out var current) && current.Number != 0 ||
                state.TryGetValue("address", out var address) && address.Number != 0)
                throw new TestStepException("UnsafeReadback", title + "未确认回到安全状态。", stateKnown:false);
        }
        return new(title, extension, extension.Contract, ScpiSource.Requirement, ["JavaScript"], ["tcp", "uart"],
            stop == null ? ["none", "identity", "late", "disconnect", "malformed"] :
                ["none", "identity", "late", "disconnect", "malformed", "stuckon", "lostenable"],
            primitives, stop == null ? null : Safe)
        {
            ReaderVersion = 4, TemplateName = template,
            ServiceHelp = (stop == null ? "" : "scpi.command(text)\n") + "scpi.query(text)\n每次调用限本方法的单条指令。"
        };
    }

    private static DeviceDomain Controlled(string title, string template, InstrumentExtension extension,
        string set, string start, string read, string result, string stop, double initial)
    {
        var m = extension.Contract.Methods;
        var port = m[0].Inputs.Single();
        return Scpi(title, template, extension, [
            new(set, m[0], Default:initial, Minimum:port.Minimum, Maximum:port.Maximum, Protect:true),
            new(start, m[1], Protect:true), new(read, m[3], result), new(stop, m[2], SafeCleanup:true)
        ], m[2].Name, m[3].Name);
    }

    internal static readonly DeviceDomain Current = Controlled("直流电流源", "current", CurrentSource.Extension,
        "设置源电流", "开启电流输出", "回读源电流", "current", "关闭电流输出", .5);
    internal static readonly DeviceDomain Thermostat = Controlled("温度控制器", "controller", TemperatureController.Extension,
        "设置目标温度", "启动温控", "回读控制温度", "temperature", "停止温控", 35);
    internal static readonly DeviceDomain Volts = Scpi("直流电压表", "voltmeter", Voltmeter.Extension,
        [new("测量电压", Voltmeter.Contract.Methods[0], "voltage")]) with
    {
        ReadsOutputCircuit = true,
        ApproveLeases = SimulatorLeases.Simulator(new(DeviceLeaseScope.Item, ["measureVoltage"]))
    };
    internal static readonly DeviceDomain Ac = Scpi("交流电压源","ac-source",AcVoltageSource.Extension,
        [new("设置交流电压",AcVoltageSource.Contract.Methods[0],Default:24,Minimum:0,Maximum:250,Protect:true),
         new("设置交流频率",AcVoltageSource.Contract.Methods[1],Default:50,Minimum:1,Maximum:1000,Protect:true),
         new("开启交流输出",AcVoltageSource.Contract.Methods[2],Protect:true),
         new("回读交流电压",AcVoltageSource.Contract.Methods[4],"voltage"),
         new("关闭交流输出",AcVoltageSource.Contract.Methods[3],SafeCleanup:true)],
        AcVoltageSource.Disable,AcVoltageSource.Read) with
    {
        MinimumRunner=9,
        ApproveLeases = SimulatorLeases.Simulator(new(DeviceLeaseScope.Item, [])
            { Output=new(AcVoltageSource.Enable,AcVoltageSource.Disable,AcVoltageSource.Read,AcVoltageSource.Set)
                { SecondarySetpoint=AcVoltageSource.Frequency } })
    };
    internal static readonly DeviceDomain Amps = Scpi("直流电流表", "ammeter", Ammeter.Extension,
        [new("测量电流", Ammeter.Contract.Methods[0], "current")]);
    internal static readonly DeviceDomain Power = Scpi("直流功率分析仪", "analyzer", PowerAnalyzer.Extension,
        [new("测量有功功率", PowerAnalyzer.Contract.Methods[0], "reading.watts")]);

    private static TestDeviceMethod Capture => Oscilloscope.Contract.Methods[0];
    internal static DeviceSampling Sampling(IReadOnlyDictionary<string, TestValue> inputs)
    {
        var clock = inputs["timebase"].Fields;
        return new(inputs["channel"].Text!, (int)clock["count"].Number, clock["interval"].Number / 1_000_000d, inputs["coupling"].Text!);
    }
    internal static readonly DeviceDomain Scope = Scpi("数字示波器", "scope", Oscilloscope.Extension,
        [new("采集电压波形", Capture, "samples")
        {
            Form = new(Capture, new("channel", "通道", "CH1"), new("coupling", "耦合方式", "DC"),
                new("timebase.count", "采样点数", "200", true), new("timebase.interval", "采样间隔", "250", true))
            {
                Summary = inputs => $"{inputs["channel"]} {inputs["coupling"]}  {inputs["timebase"].Fields["count"].Number} 点"
            },
            Acquisition = v => Sampling(v.Fields)
        }]);

    internal static readonly DeviceDomain Contact = Scpi("继电器", "relay", Relay.Extension,
        [new("设置继电器", Relay.Contract.Methods[0], Protect:true)
            { Form = new(Relay.Contract.Methods[0], new FieldEditor("closed", "触点闭合", "true"))
                { Summary = inputs => inputs["closed"].Boolean ? "闭合" : "断开" } },
         new("回读闭合状态", Relay.Contract.Methods[2], "closed"),
         new("断开继电器", Relay.Contract.Methods[1], SafeCleanup:true)], Relay.Open, Relay.Read, "closed");
    internal static readonly DeviceDomain Matrix = Scpi("开关矩阵 4 × 8", "matrix", SwitchMatrix.Extension,
        [new("选择交叉点", SwitchMatrix.Contract.Methods[0], Protect:true)
            { Form = new(SwitchMatrix.Contract.Methods[0],
                new("route.row", "输入行", "1", true), new("route.column", "输出列", "1", true))
                { Summary = inputs => $"行 {inputs["route"].Fields["row"].Number} → 列 {inputs["route"].Fields["column"].Number}" } },
         new("回读通路地址", SwitchMatrix.Contract.Methods[2], "address"),
         new("断开全部通路", SwitchMatrix.Contract.Methods[1], SafeCleanup:true)], SwitchMatrix.Open, SwitchMatrix.Read, "closed");

    internal static readonly DeviceDomain[] All = [Current, Volts, Amps, Power, Scope, Thermostat, Contact, Matrix, Ac];
    internal static bool ReadsCircuit(TestContractId id) => id == DcMultimeter.Contract.Identity ||
        id == Voltmeter.Contract.Identity || id == Ammeter.Contract.Identity ||
        id == PowerAnalyzer.Contract.Identity || id == Oscilloscope.Contract.Identity;
}
