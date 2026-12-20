using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

// Narrow, hand-written projection of the DC bench for this experiment only.
namespace BenchSdk;

public readonly record struct Amperes(double Value);
public readonly record struct Watts(double Value);
public readonly record struct Volts(double Value)
{
    public static Watts operator *(Volts voltage, Amperes current) => new(voltage.Value * current.Value);
}

public interface IInstrument
{
    Task<double> QueryNumberAsync(string command, CancellationToken token);
}

public interface IMeterDriver
{
    Task<Volts> MeasureVoltageAsync(IInstrument port, CancellationToken token);
    Task<Amperes> MeasureCurrentAsync(IInstrument port, CancellationToken token);
}

public interface IBench
{
    Task SetVoltageAsync(Volts voltage, CancellationToken token);
    Task SetLoadAsync(Amperes current, CancellationToken token);
    Task<Volts> MeasureVoltageAsync(CancellationToken token);
    Task<Amperes> MeasureCurrentAsync(CancellationToken token);
    Task<bool> CheckPointAsync(Volts voltage, Amperes current, Watts power, CancellationToken token);
}

public interface IProcedure
{
    Task RunAsync(IBench bench, IReadOnlyList<Amperes> points, CancellationToken token);
}
