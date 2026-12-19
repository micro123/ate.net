using Ate.Devices;
using Ate.Instruments;

namespace Ate.Simulation;

internal static class FrameDomains
{
    private static DeviceDomain Create(string title, string name, InstrumentExtension extension, string transport,
        string method, string result, DeviceForm form, string[] faults, string help) =>
        new(title, extension, extension.Contract, TemperatureProbe.Requirement, ["JavaScript"], [transport], faults,
            [new(method, extension.Contract.Methods[0], result) { Form = form }])
        {
            TemplateName = name, ReaderVersion = 4,
            ServiceHelp = "transport.exchange(bytes, length)\n" + help
        };

    private static DeviceDomain Modbus(bool tcp)
    {
        var extension = tcp ? ModbusRegisters.Tcp : ModbusRegisters.Rtu;
        var form = new DeviceForm(extension.Contract.Methods[0],
            new("unit", "从站地址", "1", true), new("address", "起始寄存器", "0", true), new("count", "寄存器数量", "2", true))
        {
            Summary = inputs => $"站 {inputs["unit"].Number}  地址 {inputs["address"].Number} × {inputs["count"].Number}",
            CheckCombination = record =>
            {
                if (record.Fields["address"].Number + record.Fields["count"].Number > 16)
                    throw new InvalidDataException("连续读取范围不能超过第 15 号寄存器。");
            }
        };
        return Create(tcp ? "Modbus TCP" : "Modbus RTU", tcp ? "modbustcp" : "modbusrtu", extension, tcp ? "tcp" : "uart",
            "读取保持寄存器", "first", form, ["none", tcp ? "transaction" : "crc", "address", "length", "short"],
            "功能码 03 · 仅读取 0–15 号寄存器。返回首值及完整数组。");
    }

    internal static readonly DeviceDomain Rtu = Modbus(false);
    internal static readonly DeviceDomain Tcp = Modbus(true);
    internal static readonly DeviceDomain Can = Create("CAN 数据帧", "can", CanMonitor.Extension, "memory",
        "读取 CAN 数据字节", "value", new(CanMonitor.Contract.Methods[0],
            new("identifier", "帧标识（十进制）", "384", true), new("offset", "数据偏移", "0", true))
            { Summary = inputs => $"0x{(int)inputs["identifier"].Number:X3}  字节 {inputs["offset"].Number}" },
        ["none", "address", "length", "short"], "仅读取模拟数据帧 0x180–0x18F，每帧 8 字节。");
    internal static readonly DeviceDomain Sensor = Create("自定义串行采集", "sensor", SerialSensor.Extension, "uart",
        "读取传感器电压", "voltage", new(SerialSensor.Contract.Methods[0], new FieldEditor("channel", "通道", "1", true)),
        ["none", "checksum", "address", "short"], "模拟串行帧 · 4 路电压，毫伏大端编码，异或校验。");
    internal static readonly DeviceDomain[] All = [Rtu, Tcp, Can, Sensor];
}
