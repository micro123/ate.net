using Ate;
using SimpleSharp.TestEngine;

internal static class MeasurementChecks
{
    public static async Task RunAsync(string root)
    {
        var limits = Metric.All.Select(m => m.Default).ToArray();
        var program = new ProductProgram("PLUS", 2, 3, true, Window: SampleWindow.LastHalf, Limits: limits);
        var hash = program.Validate();
        var release = new Release(program, hash, DateTimeOffset.UtcNow);
        if (hash == (program with { Resistance = 200 }).Validate() ||
            hash == (program with { Limits = [limits[0] with { Low = 5 }, .. limits.Skip(1)] }).Validate())
            throw new Exception("Limits and resistance must be frozen in the plan.");
        foreach (var invalid in new[] { program with { Resistance = 0 }, program with { Limits = [new("unknown", 1, 2)] },
            program with { Limits = [limits[0], limits[0]] }, program with { Limits = [new("mean", 1, 0)] } })
        {
            try { invalid.Validate(); throw new Exception("Invalid measurement accepted"); }
            catch (InvalidDataException) { }
        }
        var inputs = new[] { "A", "B", "C", "D" }.Select(id => new StationInput(id, "MEASURE-" + id)).ToArray();
        var archive = new RunArchive(root);
        foreach (var fault in Enum.GetValues<LoadFault>())
        {
            var batch = await SimulationBatch.RunAsync(root, inputs, release, false, default, _ => { }, fault);
            foreach (var run in batch.Results)
            {
                string station = run.StationId;
                var actual = station == "C" ? fault : LoadFault.None;
                if (run.State != TestRunState.Completed || !run.EvidenceComplete || !run.Simulation ||
                    run.Verdict != (station == "D" || actual != LoadFault.None ? TestVerdict.Fail : TestVerdict.Pass))
                    throw new Exception($"{station} {actual} {run.State} {run.Verdict} {string.Join(" ", run.Errors)} " +
                        string.Join(" ", run.Steps.SelectMany(step => step.Diagnostics)));
                var samples = batch.Traces[station].Samples[128..];
                double v2 = samples.Average(s => s * s);
                double factor = actual switch { LoadFault.None => 10, LoadFault.Open => 0, _ => 20 };
                double[] expected = [samples.Max() - samples.Min(), samples.Average(), samples.Min(), samples.Max(),
                    Math.Sqrt(v2) * factor, v2 * factor];
                var rows = Metric.Results(run).ToArray();
                if (rows.Length != expected.Length) throw new Exception("Missing result after fail");
                for (int i = 0; i < expected.Length; i++)
                {
                    var row = rows[i];
                    bool pass = expected[i] >= row.Low && expected[i] <= row.High;
                    if (Math.Abs(row.Value - expected[i]) > 1e-9 || row.Unit != Metric.All[i].Unit ||
                        row.Verdict != (pass ? TestVerdict.Pass : TestVerdict.Fail) || run.Outputs[row.Id].Number != row.Value)
                        throw new Exception($"Wrong {row}, expected {expected[i]}");
                }
                var key = new RunKey(batch.Id, run.StationRunId);
                var saved = await archive.ReadAsync(key);
                var load = saved.Run.Steps.Single(s => s.Invocation.StepPath == "main/load");
                if (!saved.ReportVerified || !Metric.Results(saved.Run).SequenceEqual(rows) ||
                    load.DeviceEvidence?.Single().Role != "load" || load.Outputs["mode"].Text != actual.ToString())
                    throw new Exception("Offline measurement mismatch");
                if (station == "C")
                {
                    var delivery = new LocalDelivery(root);
                    var receipt = await delivery.DeliverAsync(key);
                    string payload = Path.Combine(root, "delivery", key.Batch.ToString("N"), key.Run.ToString("N"), "result.json");
                    var file = System.Text.Json.JsonSerializer.Deserialize<DeliveryPayload>(File.ReadAllBytes(payload));
                    if (file?.Load != new DeliveredLoad(100, actual.ToString()) ||
                        file.Measurements?.SequenceEqual(rows) != true || receipt != await delivery.DeliverAsync(key))
                        throw new Exception("Local delivery mismatch");
                }
            }
            Console.WriteLine($"Load {fault}: four stations, 24 measurements and archived verdicts verified.");
        }
    }
}
