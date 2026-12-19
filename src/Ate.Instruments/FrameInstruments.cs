using SimpleSharp.TestEngine;
using static Ate.Instruments.Ports;

namespace Ate.Instruments;

/// <summary>A bounded, read-only register bank. Each transport has its own exact driver identity.</summary>
public static class ModbusRegisters
{
    public const string Read = "readHoldingRegisters";
    private static TestDeviceInterface Create(string mode) => Interface("communication.modbus-" + mode,
        Method(Read, [Number("unit", "count", 1, 4), Number("address", "count", 0, 15), Number("count", "count", 1, 8)],
            Number("first", "count", 0, 65535),
            new TestParameter("registers", TestValueKind.Array, Element:Number("word", "count", 0, 65535))));
    public static readonly InstrumentExtension Rtu = new(Create("rtu"));
    public static readonly InstrumentExtension Tcp = new(Create("tcp"));
}

/// <summary>Classic 11-bit identifier, eight payload bytes, no physical bus access.</summary>
public static class CanMonitor
{
    public const string Read = "readDataFrame";
    public static readonly TestDeviceInterface Contract = Interface("communication.can-monitor",
        Method(Read, [Number("identifier", "count", 0x180, 0x18f), Number("offset", "count", 0, 7)],
            Number("value", "count", 0, 255), Number("identifier", "count", 0x180, 0x18f),
            new TestParameter("data", TestValueKind.Array, Element:Number("octet", "count", 0, 255))));
    public static readonly InstrumentExtension Extension = new(Contract);
}

public static class SerialSensor
{
    public const string Read = "readSensor";
    public static readonly TestDeviceInterface Contract = Interface("communication.serial-sensor",
        Method(Read, [Number("channel", "count", 1, 4)], Number("voltage", "V", 0, 5)));
    public static readonly InstrumentExtension Extension = new(Contract);
}
