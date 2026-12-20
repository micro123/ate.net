using SimpleSharp.TestEngine;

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
    private const int BlockSize = 64;
    private readonly (int Min, int Max, int Alert)[] _blocks;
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
    private readonly int _firstAlert = -1;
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
        int start = Bound(from, false);
        int end = Bound(to, true) - 1;
        return end < start ? (-1, -1) : (start, end);
        int Bound(double x, bool after)
        {
            int a = 0, b = Count;
            while (a < b)
            {
                int mid = a + (b - a) / 2;
                var value = Position(mid);
                if (value < x || after && value == x) a = mid + 1;
                else b = mid;
            }
            return a;
        }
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
        _blocks = Count > 1600 ? new (int, int, int)[(Count + BlockSize - 1) / BlockSize] : [];
        double low = double.PositiveInfinity, high = double.NegativeInfinity, mean = 0;
        int n = 0;
        for (int i = 0; i < Count; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            var state = State(i);
            if (_firstAlert < 0 && state is not (ReadingState.Pass or ReadingState.Unrated)) _firstAlert = i;
            if (state is ReadingState.Low or ReadingState.High or ReadingState.Fail) Failures++;
            if (state is ReadingState.Missing or ReadingState.Review) Reviews++;
            double v = values[i];
            if (_blocks.Length > 0)
            {
                ref var block = ref _blocks[i / BlockSize];
                if (i % BlockSize == 0) block = (i, i, -1);
                if (v < values[block.Min]) block.Min = i;
                if (v > values[block.Max]) block.Max = i;
                if (block.Alert < 0 && state is not (ReadingState.Pass or ReadingState.Unrated)) block.Alert = i;
            }
            if (!double.IsFinite(v)) continue;
            low = Math.Min(v, low);
            high = Math.Max(v, high);
            n++;
            double delta = v - mean;
            mean = double.IsFinite(delta) ? mean + delta / n : mean * ((n - 1d) / n) + v / n;
        }
        Min = n == 0 ? double.NaN : low;
        Max = n == 0 ? double.NaN : high;
        Mean = n == 0 ? double.NaN : mean;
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

    public double Position(int index) => _times?[index] ?? Start + index * (PeriodMs ?? 1);
    public string Axis(int index) => PeriodMs == null && !HasOriginalTimes ? $"#{Position(index):G}" : $"{Position(index):G8} ms";
    public int NextAlert(int after)
    {
        if (!HasAlert) return -1;
        int i = after + 1;
        while (i < Count)
        {
            if (_blocks.Length > 0 && i % BlockSize == 0)
            {
                int found = _blocks[i / BlockSize].Alert;
                if (found >= 0) return found;
                i += BlockSize;
            }
            else
            {
                if (State(i) is not (ReadingState.Pass or ReadingState.Unrated)) return i;
                i++;
            }
        }
        return _firstAlert;
    }

    // Long captures are indexed once on the reader thread. Only the two partial blocks need a raw scan.
    public (int Min, int Max) Extrema(int start, int endExclusive)
    {
        int min = start, max = start;
        for (int i = start; i < endExclusive;)
        {
            int a = i, b = i;
            if (_blocks.Length > 0 && i % BlockSize == 0 && i + BlockSize <= endExclusive)
            {
                (a, b, _) = _blocks[i / BlockSize];
                i += BlockSize;
            }
            else i++;
            if (_values[a] < _values[min]) min = a;
            if (_values[b] > _values[max]) max = b;
        }
        return (min, max);
    }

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
