using SimpleSharp.SignalProcessing;

namespace Ate.Visual;

/// <summary>Frequency and positive duty averaged over the same complete cycles.</summary>
public readonly record struct WaveTiming(double FrequencyHz, double DutyCyclePercent)
{
    public static WaveTiming? Measure(ReadOnlySpan<double> samples, double sampleRateHz, SampleStatistics statistics,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (statistics.Minimum is not double min || statistics.PeakToPeak is not double span ||
            !double.IsFinite(span) || span <= 0 || !double.IsFinite(sampleRateHz) || sampleRateHz <= 0) return null;
        // Timestamp at 50%, confirm at 30/70% so noise near the midpoint cannot create extra edges.
        var edges = new ThresholdCrossings(min + span * .5, min + span * .3, min + span * .7);
        double first = 0, last = 0, falling = 0, highTime = 0;
        int rises = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            if (!double.IsFinite(samples[i])) throw new InvalidDataException("波形含无效样点");
            if (edges.Add(i, samples[i]) is not { } edge) continue;
            double position = edge.Sample + edge.Fraction;
            if (!edge.Rising) { falling = position; continue; }
            if (rises++ == 0) first = position;
            else highTime += falling - last;
            last = position;
        }
        if (rises < 3 || last <= first) return null;
        double frequency = (rises - 1) / (last - first) * sampleRateHz;
        double duty = highTime / (last - first) * 100;
        return double.IsFinite(frequency) && frequency > 0 && duty is > 0 and < 100 ? new(frequency, duty) : null;
    }
}
