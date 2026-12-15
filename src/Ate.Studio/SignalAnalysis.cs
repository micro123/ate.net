using System.Numerics;
using SimpleSharp.Data;
using SimpleSharp.SignalProcessing;

namespace Ate;

internal sealed record SignalReading(Trace Source, double[] Values, int Warmup, SampleStatistics Statistics,
    FourierSpectrumResult? Spectrum, int Peak, double? ThdPercent, double? SnrDb)
{
    internal double? Frequency => Peak == 0 ? null : Peak * Spectrum!.Resolution;
    internal double? Amplitude => Peak == 0 ? null : Spectrum!.Amplitudes.Span[Peak];
    internal double? Phase => Peak == 0 ? null : Spectrum!.Phases.Span[Peak];

    public static SignalReading Analyze(Trace source, int window = 1, SpectrumWindow taper = SpectrumWindow.Rectangular)
    {
        int n = source.Samples.Length;
        if (n is < 2 or > 1024 || source.Samples.Any(v => !double.IsFinite(v)) ||
            !double.IsFinite(source.Period) || source.Period <= 0 || !double.IsFinite(1 / source.Period) ||
            !double.IsFinite(n * source.Period * 1000) || !Enum.IsDefined(taper))
            throw new InvalidDataException("采样数量、间隔或样点无效。");
        if (window < 1 || window > 128 || window > n - 1) throw new InvalidDataException("滤波窗口须为 1 至 128，且小于波形点数。");
        double[] values = new double[n - window + 1];
        int warmup = window - 1;
        if (window == 1) source.Samples.CopyTo(values, 0);
        else
        {
            using var filter = new SampleFilter(new(SignalProcessKind.MovingAverage, window), new DataBudget(65536));
            for (int i = 0; i < n; i++)
            {
                double value = filter.Push(source.Samples[i], source.Period);
                if (i < warmup) continue; // Keep only fully populated filter windows.
                if (!double.IsFinite(value)) throw new InvalidDataException("滤波结果无效。");
                values[i - warmup] = value;
            }
        }
        var statistics = new SampleStatisticsAccumulator();
        foreach (var v in values) statistics.Add(v);
        var stats = statistics.Snapshot;
        if (stats.PeakToPeak is not { } span || !double.IsFinite(span)) throw new InvalidDataException("峰峰值超出范围。");
        int count = 1 << BitOperations.Log2((uint)values.Length);
        if (count < FourierSpectrum.MinimumSamples) return new(source, values, warmup, stats, null, 0, null, null);
        var spectrum = FourierSpectrum.Analyze(values.AsSpan(0, count), 1 / source.Period, taper);
        int peak = 0;
        double floor = Math.Max(1e-12, Math.Abs(stats.Mean ?? 0) * 1e-13);
        var rms = spectrum.Amplitudes.Span;
        for (int i = 1; i < rms.Length; i++)
            if (rms[i] > floor && rms[i] > rms[peak]) peak = i;
        double? thd = null, snr = null;
        // Coherent samples only. Ratios avoid overflowing when values are large.
        if (peak > 0 && taper == SpectrumWindow.Rectangular && peak * 2 < rms.Length)
        {
            double harmonic = 0, residual = 0;
            for (int i = 1; i < rms.Length; i++)
            {
                if (i == peak) continue;
                double ratio = rms[i] / rms[peak];
                if (i % peak == 0 && i / peak <= 5) harmonic += ratio * ratio;
                else residual += ratio * ratio;
            }
            thd = 100 * Math.Sqrt(harmonic);
            if (residual > 1e-24) snr = -10 * Math.Log10(residual);
        }
        return new(source, values, warmup, stats, spectrum, peak, thd, snr);
    }

    internal static bool Aligned(Trace a, Trace b) =>
        a.Run != Guid.Empty && a.Run == b.Run && !string.IsNullOrEmpty(a.Clock) && a.Clock == b.Clock &&
        a.Period == b.Period && a.FirstSample == b.FirstSample && a.Samples.Length == b.Samples.Length;

    internal double? PhaseDifference(SignalReading other)
    {
        if (!Aligned(Source, other.Source) || Warmup != other.Warmup || Peak == 0 || Peak != other.Peak ||
            Spectrum == null || Peak * 2 == Spectrum.SampleCount || Spectrum.SampleCount != other.Spectrum?.SampleCount)
            return null;
        double difference = Math.IEEERemainder(other.Phase!.Value - Phase!.Value, 360);
        return difference >= 180 ? difference - 360 : difference;
    }
}
