using SimpleSharp.TestEngine;

namespace Ate.Power;

public sealed class ElectronicLoad : ITestEngineExtension
{
    public const string Set = "setCurrent", Enable = "enableInput", Disable = "disableInput", Read = "readLoad";
    public static readonly TestDeviceInterface Contract = new(new("power.dc.electronic-load", 1),
        Array.AsReadOnly<TestDeviceMethod>([
            new(Set, Array.AsReadOnly<TestParameter>([new("current", TestValueKind.Number, Unit:"A", Minimum:0)]), []),
            new(Enable, [], []), new(Disable, [], []),
            new(Read, [], Array.AsReadOnly<TestParameter>([new("current", TestValueKind.Number, Unit:"A"),
                new("enabled", TestValueKind.Boolean)]))
        ]));
    public TestExtensionId Identity => new("ate.load", 1);
    public void Register(TestExtensionBuilder builder) => builder.RegisterDeviceInterface(Contract);
}

public sealed class DcMultimeter : ITestEngineExtension
{
    public const string Voltage = "measureVoltage", Current = "measureCurrent";
    public static readonly TestDeviceInterface Contract = new(new("measurement.dc.multimeter", 1),
        Array.AsReadOnly<TestDeviceMethod>([
            new(Voltage, [], Array.AsReadOnly<TestParameter>([new("voltage", TestValueKind.Number, Unit:"V")])),
            new(Current, [], Array.AsReadOnly<TestParameter>([new("current", TestValueKind.Number, Unit:"A")]))
        ]));
    public TestExtensionId Identity => new("ate.measurement", 1);
    public void Register(TestExtensionBuilder builder) => builder.RegisterDeviceInterface(Contract);
}
