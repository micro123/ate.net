using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BenchSdk;

public sealed class LoadSweep : IProcedure
{
    public async Task RunAsync(IBench bench, IReadOnlyList<Amperes> points, CancellationToken token)
    {
        await bench.SetVoltageAsync(new Volts(5), token);
        foreach (var point in points)
        {
            await bench.SetLoadAsync(point, token);
            var voltage = await bench.MeasureVoltageAsync(token);
            var current = await bench.MeasureCurrentAsync(token);
            if (!await bench.CheckPointAsync(voltage, current, voltage * current, token))
                break;
        }
    }
}
