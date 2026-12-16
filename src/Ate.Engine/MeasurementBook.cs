using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate;

// One book per station run. Group by the recorded identity and rule, never by the displayed title alone.
internal sealed class MeasurementBook
{
    private sealed record Item(string Id, string Name, string Unit, LimitRange? Limits, string Rule = "");
    private readonly record struct Reading(double Value, TestVerdict Verdict, TestStepResult? Step);
    private readonly Dictionary<Item, List<Reading>> _items = [];
    private readonly List<MeasurementSeries> _waves = [];
    private readonly Dictionary<string, int> _findings = [];

    private void Add(Item item, Reading reading)
    {
        if (!_items.TryGetValue(item, out var values)) _items[item] = values = [];
        values.Add(reading);
    }

    private void Findings(string node, IEnumerable<PcsFinding> findings, TestStepResult? step)
    {
        int index = _findings.GetValueOrDefault(node);
        foreach (var f in findings)
            if (f.Value is double v)
                Add(new($"{node}/{++index}", f.Name, f.Unit, null, f.Rule), new(v, f.Verdict, step));
        _findings[node] = index;
    }

    private void ComponentsOf(string node, IEnumerable<Components.ComponentLine> lines, TestStepResult? step)
    {
        foreach (var line in lines)
            if (line.Number is { } number)
                Add(new(node + "/" + line.Key,line.Name,line.Unit,null,line.Rule),new(number,line.Verdict,step));
    }

    private static bool Scalar(Block b) => b.HasOutput && !b.Wave && b.Kind != BlockKind.Wait;

    internal void Observe(NodeEvent e)
    {
        if (e.Before) return;
        var b = e.Block;
        if (Scalar(b))
            Add(new(b.Id, b.Title, b.Unit, b.Judge ? new(b.Low, b.High) : null), new(e.Value, e.ReadingVerdict, null));
        if (e.Component != null) ComponentsOf(b.Id,e.Component.Lines,null);
        if (e.Capture != null) Wave(e.Capture);
        if (e.Findings.Length > 0) Findings(b.Id, e.Findings, null);
    }

    private void Wave(Trace trace, TestStepResult? step = null)
    {
        string name = trace.Label.Length == 0 ? trace.Channel : trace.Label;
        _waves.Add(new("wave/" + trace.Source, $"波形 {_waves.Count + 1}  {name}".TrimEnd(), trace.Unit, trace.Samples,
            trace.Channel, steps: step == null ? null : [step], start: trace.FirstSample * trace.Period * 1000, periodMs: trace.Period * 1000));
    }

    internal MeasurementSeries[] Snapshot()
    {
        var occurrences = new Dictionary<string, int>();
        var series = _items.Select(pair =>
        {
            var (item, readings) = pair;
            int index = occurrences[item.Id] = occurrences.GetValueOrDefault(item.Id) + 1;
            string key = index == 1 ? "item/" + item.Id : $"variant/{index}/{item.Id}";
            return new MeasurementSeries(key, item.Name, item.Unit, readings.Select(r => r.Value).ToArray(),
                item.Id.Split('/')[0], item.Limits, readings.Select(r => r.Verdict).ToArray(),
                readings.Select(r => r.Step).ToArray(), item.Rule);
        });
        return [..series, .._waves];
    }

    internal static MeasurementSeries[] Read(ArchivedRun record)
    {
        if (!record.IntegrityVerified) throw new InvalidDataException("归档校验未通过，无法回放");
        return Read(record.Run, record.Snapshot, record.Traces);
    }

    internal static MeasurementSeries[] Read(TestRunResult run, VisualProject? source, Trace[] traces)
    {
        var book = new MeasurementBook();
        var blocks = source?.Blocks.ToDictionary(b => b.Id);
        var steps = run.Steps.Where(s => s.State == TestStepState.Completed).ToArray();
        if (steps.All(s => s.RetiredAtTimestamp.HasValue))
            steps = steps.OrderBy(s => s.RetiredAtTimestamp).ToArray();
        foreach (var step in steps)
        {
            var outputs = step.Outputs;
            string? node = outputs.GetValueOrDefault("node")?.Text;
            if (node != null) book.Findings(node, PcsFinding.Read(outputs), step);
            if (node != null) book.ComponentsOf(node,Components.ComponentLine.Read(outputs),step);
            if (!outputs.TryGetValue("value", out var value) || value.Kind != TestValueKind.Number) continue;
            string? name;
            if (node != null && blocks?.GetValueOrDefault(node) is { } block && Scalar(block))
                name = outputs["title"].Text;
            else if (run.PlanId == "script-bench")
            {
                name = outputs.GetValueOrDefault("label")?.Text;
                node = outputs.GetValueOrDefault("item")?.Text ?? step.Invocation.StepPath;
                node += "/" + outputs.GetValueOrDefault("channel")?.Text;
            }
            else continue;
            if (name == null) continue;
            LimitRange? limits = outputs.TryGetValue("low", out var low) && outputs.TryGetValue("high", out var high)
                ? new(low.Number, high.Number) : null;
            book.Add(new(node, name, outputs["unit"].Text!, limits), new(value.Number, Components.ComponentLine.ScalarVerdict(outputs,step.Verdict), step));
        }
        if (run.PlanId is not ("script-bench" or VisualRun.PlanId))
            foreach (var r in Metric.Results(run))
                book.Add(new(r.Id, Metric.All.Single(m => m.Id == r.Id).Label, r.Unit, new(r.Low, r.High)),
                    new(r.Value, r.Verdict, null));
        if (traces.Length > 0)
        {
            var captured = new Dictionary<Guid, TestStepResult>();
            foreach (var step in steps)
                foreach (var output in step.Outputs.Values)
                    if (output.Kind == TestValueKind.Artifact && Guid.TryParse(output.Text, out var id))
                        captured.TryAdd(id, step);
            foreach (var trace in traces) book.Wave(trace, captured.GetValueOrDefault(trace.Source));
        }
        return book.Snapshot();
    }

    internal static MeasurementSeries[] Channels(PcsCase condition, CancellationToken token)
    {
        if (condition.Capture is not { } capture) return [];
        var columns = new Dictionary<string, double[]>();
        double[]? times = capture.Timing == null ? null : new double[condition.Count];
        capture.ReadSamples(condition, token, columns, times == null ? null : (i, t) => times[i] = t);
        return columns.Select(p => new MeasurementSeries(condition.Id + "/" + p.Key, p.Key, PcsCapture.Channels[p.Key],
            p.Value, start: condition.Ordinal ? 0 : capture.StartMs, periodMs: condition.Ordinal ? null : condition.PeriodMs,
            times: times, token: token)).ToArray();
    }
}
