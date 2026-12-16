using Ate.Scripts;
using SimpleSharp.SignalProcessing;
using SimpleSharp.TestEngine;

namespace Ate;

internal enum AttemptScope { First, Retest, All }
internal sealed record QualityItem(string Name, int Position, int Occurrence = 1)
{
    internal string Label => Name + (Position > 0 ? $"  ·  步骤 {Position}" : "") + (Occurrence > 1 ? $"  ·  第 {Occurrence} 次" : "");
}
internal sealed record QualityRun(RunSummary Summary, bool Verified, IReadOnlyDictionary<QualityItem, MeasurementResult> Items)
{
    internal static QualityRun From(RunSummary row, ArchivedRun record)
    {
        var run = record.Run;
        var data = new Dictionary<QualityItem, MeasurementResult>();
        var counts = new Dictionary<(string, int), int>();
        bool valid = row.Key.Run == run.StationRunId && row.Plan == PlanIdentity.Of(run) &&
            row.Station == run.StationId && row.Serial == run.DutId && row.State == run.State && row.Verdict == run.Verdict &&
            row.RetestGroup == run.RetestGroupId && row.Purpose == run.Purpose && row.Simulation == run.Simulation &&
            record.IntegrityVerified && record.ReportVerified;
        if (run.PlanId is "script-bench" or Visual.VisualRun.PlanId)
        {
            var steps = run.Steps.Where(s => s.Outputs.ContainsKey("label")).ToArray();
            var values = ScriptBench.Measurements(run);
            for (int i = 0; i < steps.Length; i++)
            {
                var item = values[i];
                int recipe = (int)(steps[i].Outputs.GetValueOrDefault("recipeNumber")?.Number ?? 0);
                var position = (item.Id, recipe);
                int occurrence = counts[position] = counts.GetValueOrDefault(position) + 1;
                data.Add(new(item.Id, recipe, occurrence), item);
            }
        }
        else foreach (var item in Metric.Results(run)) data.Add(new(item.Id, 0), item);
        return new(row, valid, data);
    }
}

internal sealed record QualitySample(RunSummary Run, bool Retest, MeasurementResult? Value, string Note);
internal sealed record FailureCount(string Name, int Count, double CumulativePercent);
internal sealed record QualityBin(double Lower, double Upper, int Count);
internal sealed record QualityResult(QualitySample[] Samples, string Unit, int Missing, int Invalid, int Abnormal,
    int Unverified, int Passed, int Failed, SampleStatistics Stats, double? Cpk, string Availability,
    QualityBin[] Distribution, FailureCount[] Pareto);

internal sealed class QualityAnalysis
{
    private readonly (QualityRun Run, bool Retest)[] _ordered;
    public QualityItem[] Items { get; }
    public int First { get; }
    public int FirstPassed { get; }
    public int Retests => _ordered.Length - First;
    public int Excluded { get; }
    public PlanIdentity Identity { get; }

    public QualityAnalysis(PlanIdentity plan, IEnumerable<QualityRun> runs, int excluded = 0)
    {
        Identity = plan;
        var seen = new HashSet<(Guid, string)>();
        var selected = new List<(QualityRun, bool)>();
        Excluded = excluded;
        foreach (var run in runs.OrderBy(r => r.Summary.Start).ThenBy(r => r.Summary.Key.Run))
        {
            var row = run.Summary;
            if (row.Purpose != TestRunPurpose.Simulation || !row.Simulation || row.Plan != plan) { Excluded++; continue; }
            bool retest = row.RetestGroup is { } group && !seen.Add((group, row.Serial.ToUpperInvariant()));
            if (!retest)
            {
                First++;
                if (run.Verified && row.Complete && row.State == TestRunState.Completed && row.Verdict == TestVerdict.Pass) FirstPassed++;
            }
            selected.Add((run, retest));
        }
        _ordered = selected.ToArray();
        Items = _ordered.SelectMany(entry => entry.Run.Items.Keys).Distinct().ToArray();
    }

    internal static async Task<QualityAnalysis> ReadAsync(RunArchive archive, RunIndex index, PlanIdentity plan, CancellationToken token)
    {
        var rows = new List<QualityRun>();
        foreach (var row in index.Rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.Plan != plan || row.Purpose != TestRunPurpose.Simulation || !row.Simulation) continue;
            try { rows.Add(QualityRun.From(row, await archive.ReadAsync(row.Key))); }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
            {
                rows.Add(new(row, false, new Dictionary<QualityItem, MeasurementResult>()));
            }
        }
        return new(plan, rows, index.Rows.Length - rows.Count);
    }

    public QualityResult Analyze(QualityItem? item, AttemptScope scope)
    {
        var stats = new SampleStatisticsAccumulator();
        var samples = new List<QualitySample>();
        var failures = new Dictionary<string, int>(StringComparer.Ordinal);
        void Count(string reason) => failures[reason] = failures.GetValueOrDefault(reason) + 1;
        int missing = 0, invalid = 0, abnormal = 0, unverified = 0, passed = 0, failed = 0;
        bool varied = false, mixedUnits = false;
        MeasurementResult? first = null;
        foreach (var (run, retest) in _ordered)
        {
            if (scope == AttemptScope.First && retest || scope == AttemptScope.Retest && !retest) continue;
            var row = run.Summary;
            MeasurementResult? reading = null;
            string note;
            if (row.State != TestRunState.Completed || row.Verdict is not (TestVerdict.Pass or TestVerdict.Fail))
            {
                abnormal++;
                note = "异常 " + row.State;
                Count(note);
            }
            else if (!run.Verified || !row.Complete)
            {
                unverified++;
                note = "证据待复核";
                Count(note);
            }
            else
            {
                foreach (var pair in run.Items)
                    if (pair.Value.Verdict == TestVerdict.Fail) Count(pair.Key.Label);
                if (item == null || !run.Items.TryGetValue(item, out var found))
                {
                    missing++;
                    note = "缺测";
                }
                else if (!double.IsFinite(found.Value) || !double.IsFinite(found.Low) || !double.IsFinite(found.High) ||
                    found.Low > found.High || string.IsNullOrWhiteSpace(found.Unit) ||
                    found.Verdict != (found.Value >= found.Low && found.Value <= found.High ? TestVerdict.Pass : TestVerdict.Fail))
                {
                    invalid++;
                    note = "数值或判定无效";
                }
                else if (first != null && found.Unit != first.Unit)
                {
                    mixedUnits = true;
                    invalid++;
                    note = "单位冲突";
                }
                else
                {
                    reading = found;
                    first ??= found;
                    if (first.Low != found.Low || first.High != found.High) varied = true;
                    stats.Add(found.Value);
                    if (found.Verdict == TestVerdict.Pass) { passed++; note = "合格"; }
                    else { failed++; note = "超限"; }
                }
            }
            samples.Add(new(row, retest, reading, note));
        }
        var snapshot = stats.Snapshot;
        double? cpk = null;
        string reason;
        if (mixedUnits) reason = "单位冲突";
        else if (varied) reason = "限值变化";
        else if (first == null || snapshot.ValidCount < 2) reason = "有效样本不足";
        else if (first.Low == first.High) reason = "规格宽度为零";
        else if (snapshot.SampleStandardDeviation == 0) reason = "零方差";
        else if (snapshot.SampleStandardDeviation is not { } sigma) reason = "标准差超出范围";
        else
        {
            double mean = snapshot.Mean!.Value;
            double value = Math.Min((first.High - mean) / sigma, (mean - first.Low) / sigma) / 3;
            if (double.IsFinite(value)) { cpk = value; reason = ""; }
            else reason = "计算超出范围";
        }
        double total = failures.Values.Sum(), cumulative = 0;
        var pareto = failures.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => new FailureCount(p.Key, p.Value, (cumulative += p.Value) * 100 / total)).ToArray();
        return new(samples.ToArray(), first?.Unit ?? "", missing, invalid, abnormal, unverified, passed, failed,
            snapshot, cpk, reason, Bin(samples, snapshot), pareto);
    }

    private static QualityBin[] Bin(List<QualitySample> points, SampleStatistics stats)
    {
        if (stats.Minimum is not { } min || stats.Maximum is not { } max) return [];
        if (max == min) return [new(min, max, (int)stats.ValidCount)];
        int n = Math.Clamp((int)Math.Ceiling(Math.Sqrt(stats.ValidCount)), 2, 20);
        double scale = Math.Max(Math.Abs(min), Math.Abs(max));
        double start = min / scale, width = (max / scale - start) / n;
        var bins = new int[n];
        foreach (var point in points)
            if (point.Value != null) bins[Math.Clamp((int)Math.Floor((point.Value.Value / scale - start) / width), 0, n - 1)]++;
        double Boundary(int i) => i == 0 ? min : i == n ? max : (start + width * i) * scale;
        return bins.Select((count, i) => new QualityBin(Boundary(i), Boundary(i + 1), count)).ToArray();
    }
}
