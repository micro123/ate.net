using Ate;
using Ate.Devices;
using Ate.Scripts;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.TestEngine;

internal static partial class StationChecks
{
    internal static async Task DeviceModule(string root)
    {
        var sample = ModuleExample.Create();
        var file = RunPackage.Publish(root, sample);
        var package = RunPackage.Open(file);
        var profile = DeviceStations("uart", ["S1", "S2"], shared:true, role:"meter");
        var two = package.WithStations(profile);
        var inputs = new StationInput[] { new("S1", "UNIT-1"), new("S2", "UNIT-2") };
        var batch = await two.RunAsync(root, inputs, default);
        static double[] Values(TestRunResult result, string node) => result.Steps.Where(s =>
            s.Outputs.GetValueOrDefault("node")?.Text == node).Select(s => s.Outputs["value"].Number).ToArray();
        static void Verify(TestRunResult result, double volts = 5)
        {
            Check(result.State == TestRunState.Completed && result.EvidenceComplete && result.Simulation &&
                result.Verdict == (volts == 5 ? TestVerdict.Pass : TestVerdict.Fail),
                $"{result.State} {result.Verdict} " + string.Join(" ", result.Errors));
            double[] amps = [0, .5, 1];
            double[] expected = amps.Select(i => volts - .01 - .03 * i).ToArray();
            Check(Values(result, "current").SequenceEqual(amps) && Values(result, "loadI").SequenceEqual(amps)
                && Values(result, "voltage").SequenceEqual(expected)
                && Values(result, "power").SequenceEqual(amps.Zip(expected, (i,v) => i * v))
                && Values(result, "temperature").SequenceEqual([23.5]), "coupled measurements");
            Check(result.Operations!.Select(o => o.Role).Distinct().Count() == 4 &&
                result.Operations!.TakeLast(4).Select(o => o.Operation).SequenceEqual(["disableInput","readLoad","disableOutput","readback"]) &&
                result.CleanupDurability is { Count:5 } receipts &&
                receipts.All(c => c.Intent != null && c.Retirement != null && !c.UndurableCleanup), $"cleanup {result.CleanupDurability?.Count} " +
                string.Join(",", result.Operations!.TakeLast(8).Select(o => o.Operation)));
        }
        foreach (var run in batch.Results) Verify(run);
        static string Device(TestRunResult run, string name) =>
            run.Steps.First(s => s.Outputs.GetValueOrDefault("node")?.Text == name).Outputs["identity"].Text!;
        Check(batch.Results.Select(r => Device(r,"voltage")).Distinct().Count() == 1 &&
            batch.Results.Select(r => Device(r,"setV")).Distinct().Count() == 2, "shared meter and independent sources");
        Console.WriteLine("Coupled source, load, meter and probe · shared DMM · 0 / 0.5 / 1 A · 4.99 / 4.975 / 4.96 V · 23.5 °C");
        var simultaneous = await DeviceRunner("Ate.Runner.Headless", file, new(["A","B"], StationMode.Batch,2,[]),
            Path.Combine(root, "parallel"));
        foreach (var record in simultaneous) Verify(record.Run);
        var mismatch = sample with { Blocks = sample.Blocks.Select(b => b.Id == "setV" ? b with { Value = 4.5 } : b).ToArray() };
        Verify((await VisualRun.Execute(root, mismatch, [new("A","fail")], default)).Results.Single(), 4.5);
        Console.WriteLine("Headless independent circuits ×2 and measurable voltage change with failed limits passed");
        foreach (var (role, fault) in new[] { ("probe","crc"), ("load","stuckon"), ("meter","malformed"), ("load","lostenable") })
        {
            var problem = package.WithStations(DeviceStations("uart", ["A"], role:role, fault:fault));
            var failed = (await problem.RunAsync(root, [new("A",fault)], default)).Results.Single();
            Check(failed.State == TestRunState.Error && failed.Operations!.Count(o => o.Operation == "enableInput") == 1 &&
                failed.Operations!.Any(o => o.Operation == "disableOutput") && failed.CleanupDurability is { Count:5 } receipts &&
                receipts.All(c => !c.UndurableCleanup),
                $"fault {role} {fault} {failed.State} " + string.Join(" ", failed.Errors));
        }
        Console.WriteLine("Module shutdown · probe CRC, stuck load, malformed measurement and ambiguous load enable passed");

        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var single = package.WithStations(DeviceStations("uart", ["A"], role:"load"));
        var stopped = (await single.RunAsync(root, [new("A","cancel-module")], cancel.Token, reading:e =>
        {
            if (!e.Before && e.Block.Id == "loadOn") cancel.Cancel();
        })).Results.Single();
        Check(stopped.State == TestRunState.Cancelled && stopped.Operations!.Count(o => o.Operation == "enableInput") == 1 &&
            stopped.Operations!.TakeLast(4).Select(o => o.Operation)
                .SequenceEqual(["disableInput","readLoad","disableOutput","readback"]) &&
            stopped.CleanupDurability!.All(c => c.Retirement != null && !c.UndurableCleanup),
            "cancel active module " + stopped.State + " " + string.Join(" ", stopped.Errors));
        Verify((await single.RunAsync(root, [new("A","fresh-module")], default)).Results.Single());
        var split = DeviceStations("uart", ["S1","S2"], role:"meter");
        split.Mappings[0] = split.Mappings[0] with { Connection = new("uart", TimeoutMs:150, Fault:"late") };
        var isolated = await package.WithStations(split).RunAsync(root,
            [new("S1","timeout-meter"), new("S2","independent-meter")], default);
        var timedOut = isolated.Results.Single(r => r.StationId == "S1");
        Check(timedOut.State == TestRunState.Error && timedOut.Operations!.Count(o => o.Operation == "measureVoltage") == 1 &&
            timedOut.Operations!.TakeLast(4).Select(o => o.Operation)
                .SequenceEqual(["disableInput","readLoad","disableOutput","readback"]),
            "meter timeout cannot replay the measurement or suppress shutdown " + string.Join(" ", timedOut.Errors));
        Verify(isolated.Results.Single(r => r.StationId == "S2"));
        Check(BenchReservation.InUse == 0, "module resources retired");
        Console.WriteLine("Cancellation with load and source enabled · trusted off/readback · fresh session · one meter timeout isolated from peer");
    }
}
