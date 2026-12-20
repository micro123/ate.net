using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Ate.Power;
using SimpleSharp.TestEngine;

// A deliberately small, fixed DC protocol. The host witnesses every reading and owns the verdict.
internal sealed class Sweep(string runtime, CancellationTokenSource interrupt) : ITestEngineExtension, ITestStep
{
    public TestExtensionId Identity { get; } = new("example.sweep", 1);
    public void Register(TestExtensionBuilder builder) => builder.RegisterStep(new("example.scan", 1,
        [new("last", TestValueKind.Number, Unit: "A", Minimum: 0, Maximum: 5), new("interrupt", TestValueKind.Boolean)],
        [Series("volts", "V"), Series("amps", "A"), Series("watts", "W")], () => this)
    {
        RequiredDeviceInterfaces = Simulation.Contracts.ToDictionary(x => x.Key, x => x.Value.Identity)
    });
    private static TestParameter Series(string name, string unit) =>
        new(name, TestValueKind.Array, Element: new("point", TestValueKind.Number, Unit: unit));

    public async Task<TestStepOutput> ExecuteAsync(TestStepContext context, CancellationToken token)
    {
        await context.RegisterCleanupAsync("off", ShutDown, maximumDeviceOperations: 4);
        await using var worker = new Child(runtime, "procedure");
        var last = context.Inputs["last"].Number;
        var output = new Dictionary<string, List<TestValue>>
        {
            ["volts"] = [], ["amps"] = [], ["watts"] = []
        };
        var pass = true;
        await worker.Send(new("start", last), token);
        await Require(new("setVoltage", 5));
        await context.DeviceAsync("supply", VoltageSource.SetVoltage,
            new Dictionary<string, TestValue> { ["voltage"] = TestValue.Numeric(5, "V") }, token);
        await context.DeviceAsync("supply", VoltageSource.EnableOutput, cancellationToken: token);
        await Respond(0);
        foreach (var target in new[] { 0, 0.5, last })
        {
            await Require(new("setCurrent", target));
            await context.DeviceAsync("load", ElectronicLoad.Set,
                new Dictionary<string, TestValue> { ["current"] = TestValue.Numeric(target, "A") }, token);
            if (target == 0) await context.DeviceAsync("load", ElectronicLoad.Enable, cancellationToken: token);
            if (context.Inputs["interrupt"].Boolean && target == 0.5)
            {
                interrupt.Cancel();
                await Task.Delay(TimeSpan.FromSeconds(2), token);
                throw new TimeoutException("The engine did not deliver cancellation.");
            }
            await Respond(0);

            var v = await Measure(DcMultimeter.Voltage, "voltage");
            var i = await Measure(DcMultimeter.Current, "current");
            var power = TestValue.Numeric(v.Number * i.Number, "W");
            await Require(new("check", v.Number, i.Number, power.Number));
            output["volts"].Add(v);
            output["amps"].Add(i);
            output["watts"].Add(power);
            pass = v.Number is >= 4.95 and <= 5.05 && Math.Abs(i.Number - target) <= 0.01;
            await Respond(pass ? 1 : 0);
            if (!pass) break;
        }
        await Require(new("done"));
        return new(output.ToDictionary(pair => pair.Key, pair => TestValue.List(pair.Value)),
            pass ? TestVerdict.Pass : TestVerdict.Fail);

        async Task Require(Frame expected)
        {
            if (await worker.Receive(token) != expected) throw new InvalidDataException($"Expected {expected.Kind}.");
        }
        Task Respond(double value) => worker.Send(new("number", value), token);
        async Task<TestValue> Measure(string method, string field)
        {
            await Require(new(method));
            var values = await context.DeviceAsync("meter", method, cancellationToken: token);
            await Respond(values[field].Number);
            return values[field];
        }
    }

    private static async Task ShutDown(TestStepContext ctx, CancellationToken token)
    {
        await ctx.DeviceAsync("load", ElectronicLoad.Disable, cancellationToken: token);
        await ctx.DeviceAsync("supply", VoltageSource.DisableOutput, cancellationToken: token);
        var load = await ctx.DeviceAsync("load", ElectronicLoad.Read, cancellationToken: token);
        var supply = await ctx.DeviceAsync("supply", VoltageSource.Readback, cancellationToken: token);
        if (load["enabled"].Boolean || supply["reading"].Fields["enabled"].Boolean)
            throw new TestStepException("OutputStillEnabled", "Unconfirmed simulator shutdown.", stateKnown: false);
    }
}
