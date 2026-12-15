using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.ScpiSimulation;

namespace Ate;

public static class SimulationBatch
{
    public static async Task<BatchResult> RunAsync(string storage, IReadOnlyList<StationInput> inputs, Release release,
        bool disconnect, CancellationToken token, Action<TestRunResult> onCompleted, LoadFault loadFault = LoadFault.None)
    {
        RunData.Validate(inputs);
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
                if (RunData.ReadTrace(workspace.Data, result) is { } trace) traces.Add(result.StationId, trace);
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

}
