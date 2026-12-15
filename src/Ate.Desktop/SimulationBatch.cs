using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.ScpiSimulation;

namespace Ate;

public sealed record StationInput(string Id, string Serial);
public sealed record Trace(Guid Source, double[] Samples, double Period, string Unit = "V");
public sealed record BatchResult(Guid Id, string Directory, IReadOnlyList<TestRunResult> Results,
    IReadOnlyDictionary<string, Trace> Traces);

public static class SimulationBatch
{
    internal static void Validate(IReadOnlyList<StationInput> inputs)
    {
        if (!inputs.Select(input => input.Id).SequenceEqual(new[] { "A", "B", "C", "D" }) ||
            inputs.Any(input => string.IsNullOrWhiteSpace(input.Serial) || input.Serial.Length > 48 ||
                input.Serial != input.Serial.Trim() || input.Serial.Any(char.IsControl)) ||
            inputs.Select(input => input.Serial).Distinct(StringComparer.OrdinalIgnoreCase).Count() != inputs.Count)
            throw new ArgumentException("请检查工位及序列号。");
    }

    public static async Task<BatchResult> RunAsync(string storage, IReadOnlyList<StationInput> inputs, Release release,
        bool disconnect, CancellationToken token, Action<TestRunResult> onCompleted, LoadFault loadFault = LoadFault.None)
    {
        Validate(inputs);
        token.ThrowIfCancellationRequested();
        var id = Guid.NewGuid();
        var root = Path.Combine(storage, id.ToString("N"));
        await using var workspace = new ScpiSimulationWorkspace(root,
            disconnect ? ScpiSimulationFault.Disconnect : ScpiSimulationFault.None);
        var plan = ProgramCatalog.Prepare(workspace, release);
        await SimulatedLoad.ConnectAsync(workspace, release, token, loadFault);
        var runs = new List<TestRun>();
        try
        {
            foreach (var input in inputs)
            {
                var options = new TestRunOptions(CampaignId: id, Purpose: TestRunPurpose.Simulation,
                    Report: workspace.Configuration.ReportTemplates[0],
                    ReportDirectory: Path.Combine(root, "reports", input.Id), ReportRequired: true);
                runs.Add(workspace.Host.Submit(input.Id, input.Serial, plan, null, token, options));
            }
            var results = await Task.WhenAll(runs.Select(async run =>
            {
                var result = await run.Completion;
                if (!result.Simulation && result.State == TestRunState.Completed)
                    throw new InvalidDataException("缺少仿真设备身份。");
                onCompleted(result);
                return result;
            }));
            if (workspace.Rack.SharedOverlap || !workspace.Rack.AllDutsOff)
                throw new InvalidDataException("仿真资源检查失败，请复核本批记录。");
            var traces = new Dictionary<string, Trace>();
            foreach (var result in results)
            {
                if (ReadTrace(workspace.Data, result) is { } trace) traces.Add(result.StationId, trace);
            }
            return new(id, root, results, traces);
        }
        catch
        {
            foreach (var run in runs) run.Cancel();
            await Task.WhenAll(runs.Select(run => run.Completion));
            throw;
        }
    }

    internal static Trace? ReadTrace(TestDataStore data, TestRunResult result)
    {
        bool script = result.PlanId == "script-bench";
        var raw = result.Steps.Select(s => s.Outputs.GetValueOrDefault(script ? "wave" : "raw"))
            .FirstOrDefault(v => v?.Kind == TestValueKind.Artifact);
        if (raw is null) return null;
        Guid source = Guid.Parse(raw.Text!);
        using var reader = data.OpenArtifact(source);
        var descriptor = reader.Artifact.Descriptor;
        var meta = descriptor.Metadata;
        if (descriptor.StationRunId != result.StationRunId || descriptor.Kind != TestDataKind.RawDevice ||
            descriptor.Source != (script ? "ScriptFloat64LE/v1" : "ScpiFloat64LE/v1") || meta is null ||
            (!script && meta["unit"].Text != "V") ||
            meta["samplePeriod"].Unit != "s" || meta["samplePeriod"].Number <= 0 ||
            (script ? meta["sampleCount"].Number is < 2 or > 1024 : meta["sampleCount"].Number != ScpiSimulationWorkspace.Waveform.Samples) ||
            reader.Stream.Length != meta["sampleCount"].Number * sizeof(double))
            throw new InvalidDataException("波形来源或格式与仿真程序不一致。");
        using var binary = new BinaryReader(reader.Stream);
        var values = new double[(int)meta["sampleCount"].Number];
        for (int i = 0; i < values.Length; i++) values[i] = binary.ReadDouble();
        return new(source, values, meta["samplePeriod"].Number, meta["unit"].Text!);
    }
}
