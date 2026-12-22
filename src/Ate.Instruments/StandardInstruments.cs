using SimpleSharp.TestEngine;
using static Ate.Instruments.Ports;

namespace Ate.Instruments;

/// <summary>Versioned interfaces only. The host chooses the provider, policy and transport.</summary>
public sealed class InstrumentExtension(TestDeviceInterface contract, params TestDomainType[] types) : ITestEngineExtension
{
    public TestDeviceInterface Contract => contract;
    public TestExtensionId Identity { get; } = new("ate." + contract.Identity.Id, contract.Identity.Version);
    public void Register(TestExtensionBuilder builder)
    {
        if (contract == SwitchMatrix.Contract) builder.RegisterUnit("index");
        foreach (var type in types) builder.RegisterDomainType(type);
        builder.RegisterDeviceInterface(contract);
    }
}

internal static class Ports
{
    internal static TestParameter Number(string name, string unit, double? min = null, double? max = null) =>
        new(name, TestValueKind.Number, Unit:unit, Minimum:min, Maximum:max);
    internal static TestParameter Flag(string name) => new(name, TestValueKind.Boolean);
    internal static TestParameter Choice(string name, params string[] choices) =>
        new(name, TestValueKind.Text, Choices:Array.AsReadOnly(choices));
    internal static TestDomainType Record(string id, params TestParameter[] members) =>
        new(new(id, 1), new("record", TestValueKind.Record, Members:Array.AsReadOnly(members)));
    internal static TestDeviceMethod Method(string name, TestParameter[] inputs, params TestParameter[] outputs) =>
        new(name, Array.AsReadOnly(inputs), Array.AsReadOnly(outputs));
    internal static TestDeviceInterface Interface(string name, params TestDeviceMethod[] methods) =>
        new(new(name, 1), Array.AsReadOnly(methods));
}

public static class AcVoltageSource
{
    public const string Set = "setVoltage", Frequency = "setFrequency", Enable = "enableOutput",
        Disable = "disableOutput", Read = "readback";
    public static readonly TestDeviceInterface Contract = Interface("power.ac.voltage-source",
        Method(Set, [Number("voltage", "V", 0, 250)]), Method(Frequency, [Number("frequency","Hz",1,1000)]),
        Method(Enable, []), Method(Disable, []),
        Method(Read, [], Number("voltage","V",0,250), Number("frequency","Hz",1,1000), Flag("enabled")));
    public static readonly InstrumentExtension Extension = new(Contract);
}

public static class CurrentSource
{
    public const string Set = "setCurrent", Enable = "enableOutput", Disable = "disableOutput", Read = "readCurrent";
    public static readonly TestDeviceInterface Contract = Interface("power.dc.current-source",
        Method(Set, [Number("current", "A", 0, 2)]), Method(Enable, []), Method(Disable, []),
        Method(Read, [], Number("current", "A", 0, 2), Flag("enabled")));
    public static readonly InstrumentExtension Extension = new(Contract);
}

public static class Voltmeter
{
    public static readonly TestDeviceInterface Contract = Interface("measurement.dc.voltmeter",
        Method("measureVoltage", [], Number("voltage", "V", 0, 30)));
    public static readonly InstrumentExtension Extension = new(Contract);
}

public static class Ammeter
{
    public static readonly TestDeviceInterface Contract = Interface("measurement.dc.ammeter",
        Method("measureCurrent", [], Number("current", "A", 0, 5)));
    public static readonly InstrumentExtension Extension = new(Contract);
}

public static class PowerAnalyzer
{
    public static readonly TestDomainType Reading = Record("measurement.dc.power-reading",
        Number("voltage", "V", 0, 30), Number("current", "A", 0, 5), Number("watts", "W", 0, 150));
    public static readonly TestDeviceInterface Contract = Interface("measurement.dc.power-analyzer",
        Method("measurePower", [], Reading.Port("reading")));
    public static readonly InstrumentExtension Extension = new(Contract, Reading);
}

public static class Oscilloscope
{
    public const int MaximumSamples = 256;
    public static readonly TestDomainType Timebase = Record("measurement.scope.timebase",
        Number("count", "count", 8, MaximumSamples), Number("interval", "us", 10, 1000));
    public static readonly TestDeviceInterface Contract = Interface("measurement.oscilloscope",
        Method("capture", [Choice("channel", "CH1", "CH2"), Timebase.Port("timebase"), Choice("coupling", "DC", "AC")],
            new TestParameter("samples", TestValueKind.Array, Element:Number("sample", "V", -31, 31))));
    public static readonly InstrumentExtension Extension = new(Contract, Timebase);
}

public static class TemperatureController
{
    public const string Set = "setTemperature", Enable = "startControl", Disable = "stopControl", Read = "readTemperature";
    public static readonly TestDeviceInterface Contract = Interface("thermal.controller",
        Method(Set, [Number("target", "degC", 0, 80)]), Method(Enable, []), Method(Disable, []),
        Method(Read, [], Number("temperature", "degC", 0, 80), Flag("enabled")));
    public static readonly InstrumentExtension Extension = new(Contract);
}

public static class Relay
{
    public const string Set = "setRelay", Open = "openRelay", Read = "readRelay";
    public static readonly TestDeviceInterface Contract = Interface("switching.relay",
        Method(Set, [Flag("closed")]), Method(Open, []), Method(Read, [], Flag("closed")));
    public static readonly InstrumentExtension Extension = new(Contract);
}

public static class SwitchMatrix
{
    public const string Select = "selectRoute", Open = "openAll", Read = "readRoute";
    public static readonly TestDomainType Route = Record("switching.matrix.route",
        Number("row", "index", 1, 4), Number("column", "index", 1, 8));
    public static readonly TestDeviceInterface Contract = Interface("switching.matrix",
        Method(Select, [Route.Port("route")]), Method(Open, []),
        Method(Read, [], Number("address", "index", 0, 408), Flag("closed")));
    public static readonly InstrumentExtension Extension = new(Contract, Route);
}
