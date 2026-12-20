using System;
using System.IO;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using BenchSdk;

internal sealed class Worker : IBench, IInstrument
{
    private static T Load<T>(string name)
    {
        var file = Path.Combine(AppContext.BaseDirectory, name + ".dll");
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(file);
        var type = assembly.GetType(name, throwOnError: true)!;
        if (!typeof(T).IsAssignableFrom(type)) throw new InvalidDataException(name);
        return (T)Activator.CreateInstance(type)!;
    }

    public static async Task Main(string[] args)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        var io = new Worker();
        if (args is ["meter"])
        {
            var driver = Load<IMeterDriver>("Meter");
            while (await Console.In.ReadLineAsync(token) is string line)
            {
                var value = Frame.Read(line).Kind switch
                {
                    "measureVoltage" => (await driver.MeasureVoltageAsync(io, token)).Value,
                    "measureCurrent" => (await driver.MeasureCurrentAsync(io, token)).Value,
                    _ => throw new InvalidDataException("Unknown meter operation.")
                };
                Console.WriteLine(new Frame("reading", value).Encode());
            }
        }
        else if (args is ["procedure"])
        {
            var test = Load<IProcedure>("LoadSweep");
            var last = Frame.Read(await Console.In.ReadLineAsync(token)).Number("start");
            try { await test.RunAsync(io, [new(0), new(0.5), new(last)], token); }
            catch (EndOfStreamException) { return; } // Host cancelled at an operation boundary.
            Console.WriteLine(new Frame("done").Encode());
        }
        else throw new ArgumentException("Unknown worker role.");
    }

    private static async Task<double> Exchange(Frame message, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Console.WriteLine(message.Encode());
        var line = await Console.In.ReadLineAsync(token) ?? throw new EndOfStreamException();
        return Frame.Read(line).Number("number");
    }

    public Task<double> QueryNumberAsync(string command, CancellationToken token) =>
        Exchange(new("query", Query: command), token);

    public Task SetVoltageAsync(Volts voltage, CancellationToken token) =>
        Exchange(new("setVoltage", voltage.Value), token);

    public Task SetLoadAsync(Amperes load, CancellationToken token) =>
        Exchange(new("setCurrent", load.Value), token);

    public async Task<Volts> MeasureVoltageAsync(CancellationToken token) =>
        new(await Exchange(new("measureVoltage"), token));

    public async Task<Amperes> MeasureCurrentAsync(CancellationToken token) =>
        new(await Exchange(new("measureCurrent"), token));

    public async Task<bool> CheckPointAsync(Volts voltage, Amperes current, Watts power, CancellationToken token) =>
        await Exchange(new("check", voltage.Value, current.Value, power.Value), token) == 1;
}
