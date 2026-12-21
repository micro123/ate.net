using SimpleSharp.TestEngine;
using SimpleSharp.SignalProcessing;
using SimpleSharp.Data;

namespace Ate;

public enum ReadingState { Unrated, Pass, Low, High, Fail, Review, Missing }

public readonly record struct LimitRange(double Low, double High)
{
    public bool Valid => double.IsFinite(Low) && double.IsFinite(High) && Low <= High;

    public ReadingState Compare(double value) => !double.IsFinite(value) ? ReadingState.Missing :
        !Valid ? ReadingState.Review : value < Low ? ReadingState.Low :
        value > High ? ReadingState.High : ReadingState.Pass;
}

// One item, unit and rule per series. Acquisitions keep their original arrays, not one object per sample.
public sealed class MeasurementSeries
{
    private readonly double[] _values;
    private readonly TestVerdict[]? _verdicts;
    private readonly TestStepResult?[]? _steps;
    private readonly double[]? _times;
    public MeasurementTrace Trace { get; }
    public string Key { get; }
    public string Title { get; }
    public string Unit { get; }
    public string Node { get; }
    public string Rule { get; }
    public LimitRange? Limits { get; }
    public double Start { get; }
    public bool HasOriginalTimes => _times != null;
    public double? PeriodMs { get; }
    public int Count => _values.Length;
    public double this[int index] => _values[index];
    public double Min { get; }
    public double Max { get; }
    public double Mean { get; }
    public int Failures { get; }
    public int Reviews { get; }
    public bool HasAlert => Failures + Reviews > 0;

    public static MeasurementSeries FromSamples(string key, string title, string unit,
        ReadOnlySpan<double> values, double? periodMs = null, double? start = null,
        ReadOnlySpan<double> timestampsMs = default, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(title) || unit == null ||
            periodMs is double period && (!double.IsFinite(period) || period <= 0) ||
            start is double first && !double.IsFinite(first) ||
            !timestampsMs.IsEmpty && (periodMs == null || timestampsMs.Length != values.Length))
            throw new InvalidDataException("序列来源、时间依据或长度无效");
        for (int i = 0; i < values.Length; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            if (!double.IsFinite(values[i]) || !timestampsMs.IsEmpty && (!double.IsFinite(timestampsMs[i]) ||
                i > 0 && timestampsMs[i] <= timestampsMs[i - 1]))
                throw new InvalidDataException("采样值或时间顺序无效");
        }
        return new(key, title, unit, values.ToArray(), start: start ?? (periodMs == null ? 1 : 0),
            periodMs: periodMs, times: timestampsMs.IsEmpty ? null : timestampsMs.ToArray(), token: token);
    }

    // Inclusive visible endpoints, independent of execution's half-open statistics windows.
    public (int First, int Last) Range(double from, double to)
    {
        if (!double.IsFinite(from) || !double.IsFinite(to) || from > to) throw new InvalidDataException("显示范围无效");
        var range = Trace.Range(from, to);
        return range.IsEmpty ? (-1, -1) : ((int)range.Start, (int)range.End - 1);
    }

    internal MeasurementSeries(string key, string title, string unit, double[] values, string node = "",
        LimitRange? limits = null, TestVerdict[]? verdicts = null, TestStepResult?[]? steps = null,
        string rule = "", double start = 1, double? periodMs = null, double[]? times = null, CancellationToken token = default)
    {
        Key = key;
        Title = title;
        Unit = unit;
        Node = node;
        Limits = limits;
        Rule = rule;
        Start = start;
        PeriodMs = periodMs;
        _values = values;
        _verdicts = verdicts;
        _steps = steps;
        _times = times;
        int failures = 0, reviews = 0;
        var accumulator = new SampleStatisticsAccumulator(includeDeviation: false);
        Trace = new(values, start, periodMs ?? 1, times, i =>
        {
            var state = State(i);
            if (state is ReadingState.Low or ReadingState.High or ReadingState.Fail) ++failures;
            if (state is ReadingState.Missing or ReadingState.Review) ++reviews;
            accumulator.Add(values[i]);
            return state is not (ReadingState.Pass or ReadingState.Unrated);
        }, token);
        Failures = failures;
        Reviews = reviews;
        var stats = accumulator.Snapshot;
        Min = stats.Minimum ?? double.NaN;
        Max = stats.Maximum ?? double.NaN;
        Mean = stats.Mean ?? double.NaN;
    }

    public ReadingState State(int index)
    {
        if ((uint)index >= Count || !double.IsFinite(_values[index])) return ReadingState.Missing;
        var compared = Limits?.Compare(_values[index]) ?? ReadingState.Unrated;
        return _verdicts?[index] switch
        {
            TestVerdict.Indeterminate => ReadingState.Review,
            TestVerdict.Fail => compared is ReadingState.Low or ReadingState.High ? compared : ReadingState.Fail,
            TestVerdict.Pass => compared is ReadingState.Unrated or ReadingState.Pass ? ReadingState.Pass : ReadingState.Review,
            TestVerdict.NotEvaluated => ReadingState.Unrated,
            _ => compared
        };
    }

    // For an acquisition all samples belong to one invocation. Scalars can have one invocation per point.
    internal TestVerdict[] OriginalVerdicts => _verdicts ?? [];
    private TestStepResult? Step(int index) => _steps?[_steps.Length == 1 ? 0 : index];
    public DateTimeOffset? Completed(int index) => PeriodMs == null ? Step(index)?.RetiredAtUtc : null;
    public Guid? Invocation(int index) => Step(index)?.Invocation.InvocationId;

    internal void Export(string path, TestRunResult? run, string source, CancellationToken token)
    {
        static string Field(string text)
        {
            if ("=+-@".Contains(text.TrimStart().FirstOrDefault())) text = "'" + text;
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var writer = new StreamWriter(temp))
            {
                writer.WriteLine($"index,{(PeriodMs == null && !HasOriginalTimes ? "ordinal" : "time_ms")},completed_utc,value,unit,state,low,high,range_source,run_id,station,serial,source,series,name,invocation_id");
                string range = ReviewBand ? "observation" : Limits != null ? "test" : "";
                string unit = Field(Unit);
                string identity = $"{run?.StationRunId:N},{Field(run?.StationId ?? "")},{Field(run?.DutId ?? "")},{Field(source)},{Field(Key)},{Field(Title)}";
                for (int i = 0; i < Count; i++)
                {
                    if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                    writer.WriteLine(FormattableString.Invariant(
                        $"{i},{Position(i):R},{Completed(i)?.UtcDateTime:O},{this[i]:R},{unit},{State(i)},{Limits?.Low:R},{Limits?.High:R},{range},{identity},{Invocation(i):N}"));
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path);
        }
        finally { File.Delete(temp); }
    }

    public double Position(int index) => Trace.Position(index);
    public string Axis(int index) => PeriodMs == null && !HasOriginalTimes ? $"#{Position(index):G}" : $"{Position(index):G8} ms";
    public int NextAlert(int after) => Trace.NextMarked(after);
    public (int Min, int Max) Extrema(int start, int endExclusive) => Trace.Extrema(start, endExclusive);

    // A local review band is valid only for measurements without a test decision.
    public bool CanSetBand => Limits == null && Rule.Length == 0 &&
        (_verdicts == null || _verdicts.All(v => v == TestVerdict.NotEvaluated));
    public bool ReviewBand => Limits != null && _verdicts == null;
    public MeasurementSeries WithBand(LimitRange range, CancellationToken token = default)
    {
        if (!CanSetBand || !range.Valid) throw new InvalidOperationException("观察范围无效或已存在判据");
        return new(Key, Title, Unit, _values, Node, range, steps: _steps, start: Start, periodMs: PeriodMs,
            times: _times, token: token);
    }
}
