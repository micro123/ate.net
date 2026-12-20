using BenchSdk;
using System.Threading;
using System.Threading.Tasks;

public static class TestItems
{
    public static async Task<bool> OutputAsync(IBench bench, Volts voltage, Amperes current, CancellationToken token)
    {
        var power = voltage * current;
        return await bench.CheckOutputAsync(voltage, current, power, token);
    }
}
