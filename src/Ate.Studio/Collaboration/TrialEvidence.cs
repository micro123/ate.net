using Ate.DataFiles;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Collaboration;

// Wire projection for isolated, built-in simulations. Never return a TestRunResult, a
// diagnostic string, or an archive location to a client.
internal sealed record TrialStep(int Position,string Node,string Kind,AxisPoint[] Axes,string State,
    string Verdict,double? Value,string Unit,double? Low,double? High);

internal sealed record TrialEvidence(string Execution,string Verdict,bool Complete,TrialStep[] Steps)
{
    internal const int PageSize = 40;

    internal static TrialEvidence From(VisualProject project,BatchResult batch,TestRunResult run)
    {
        if (!run.Simulation || run.Purpose != TestRunPurpose.LiveDebug ||
            run.Inputs.GetValueOrDefault("sourceHash")?.Text != project.Digest() ||
            run.Inputs.GetValueOrDefault("positionHash")?.Text != DataExport.PlanHash(batch.Positions))
            throw new InvalidDataException();
        var nodes = project.Blocks.ToDictionary(b => b.Id);
        var calls = run.Steps.ToDictionary(s => s.Invocation.StepPath);
        var rows = new List<TrialStep>();
        foreach (var position in batch.Positions)
        {
            var b = project.Resolve(nodes[position.Node]);
            calls.TryGetValue($"main/n{position.Index}",out var step);
            if (step != null && (step.Invocation.StationRunId != run.StationRunId ||
                step.Outputs.TryGetValue("node",out var actual) && actual.Text != b.Id))
                throw new InvalidDataException();
            // A skipped instruction has a completed engine call but no output node.
            bool skipped = step?.State == TestStepState.Completed && !step.Outputs.ContainsKey("node");
            double? value = !skipped && b.HasOutput && step?.State == TestStepState.Completed &&
                step.Outputs.TryGetValue("value",out var v) && v.Kind == TestValueKind.Number ? v.Number : null;
            string state = skipped ? "Skipped" : step?.State.ToString() ?? "NotRecorded";
            rows.Add(new(position.Index,b.Id,b.Kind.ToString(),position.Axes,state,
                step?.Verdict.ToString() ?? "NotEvaluated",value,b.Unit,b.Judge ? b.Low : null,b.Judge ? b.High : null));
        }
        if (rows.Count == 0 || run.State == TestRunState.Completed && rows.Any(r => r.State == "NotRecorded"))
            throw new InvalidDataException();
        return new(run.State.ToString(),run.Verdict.ToString(),run.EvidenceComplete,[..rows]);
    }

    internal async Task Write(Stream output,CancellationToken token)
    {
        await StudioLink.Send(output,Steps.Length,token);
        foreach (var page in Steps.Chunk(PageSize))
            await StudioLink.Send(output,this with { Steps=page },token);
        await output.FlushAsync(token);
    }

    internal static async Task<TrialEvidence?> Read(Stream input,CancellationToken token)
    {
        var rows = new List<TrialStep>();
        TrialEvidence? header = null;
        var count = await StudioLink.Receive<int>(input,token);
        if (count is < 1 or > 1000) throw new InvalidDataException();
        while (rows.Count < count)
        {
            var part = await StudioLink.Receive<TrialEvidence>(input,token);
            header ??= part;
            if (part.Execution != header.Execution || part.Verdict != header.Verdict || part.Complete != header.Complete ||
                part.Steps.Length is 0 or > PageSize || rows.Count+part.Steps.Length > count)
                throw new InvalidDataException();
            foreach (var row in part.Steps)
            {
                if (row.Position != rows.Count) throw new InvalidDataException();
                rows.Add(row);
            }
        }
        return header == null ? null : header with { Steps=[..rows] };
    }
}
