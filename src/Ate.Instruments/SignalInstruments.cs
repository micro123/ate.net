using SimpleSharp.TestEngine;
using static Ate.Instruments.Ports;

namespace Ate.Instruments;

/// <summary>Apply both outputs together. Only the host cleanup callback may finish a session.</summary>
public static class DualGenerator
{
    public const string Configure = "configurePair", Finish = "finishOutputs";
    public static readonly TestDeviceInterface Contract = Interface("signal.dual-generator",
        Method(Configure, [
            Choice("wave1","sine","rectangle"), Number("hz1","Hz",1,100_000), Number("vpp1","V",.001,20),
            Choice("wave2","sine","rectangle"), Number("hz2","Hz",1,100_000), Number("vpp2","V",.001,20)
        ]),
        Method(Finish, [Flag("restore")]));
    public static readonly InstrumentExtension Extension = new(Contract);
}

/// <summary>The host owns the sample buffer. Only a single-use operation receipt crosses the value boundary.</summary>
public static class WaveformRecorder
{
    public const string Read = "recordVoltage";
    public static readonly TestDeviceInterface Contract = Interface("measurement.waveform-recorder",
        Method(Read, [Choice("channel","CH1","CH2","CH3","CH4")], new TestParameter("capture", TestValueKind.Text)));
    public static readonly InstrumentExtension Extension = new(Contract);
}
