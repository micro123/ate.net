using System.Threading;
using System.Threading.Tasks;
using BenchSdk;

public sealed class Meter : IMeterDriver
{
    public async Task<Volts> MeasureVoltageAsync(IInstrument port, CancellationToken token) =>
        new Volts(await port.QueryNumberAsync("MEAS:VOLT?", token));

    public async Task<Amperes> MeasureCurrentAsync(IInstrument port, CancellationToken token) =>
        new Amperes(await port.QueryNumberAsync("MEAS:CURR?", token));
}
