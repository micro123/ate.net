namespace Ate.Visual;

public static class Signals
{
    public static bool WaveInput(BlockKind kind) => kind is BlockKind.Filter or BlockKind.Rms or BlockKind.Span or BlockKind.Spectrum
        or BlockKind.Mean or BlockKind.Minimum or BlockKind.Maximum or BlockKind.StdDev;
    public static bool HasInput(BlockKind kind) => kind is not (BlockKind.Capture or BlockKind.Group or BlockKind.Break or
        BlockKind.Wait or BlockKind.Read or BlockKind.Sweep or BlockKind.Retest or BlockKind.Constant or BlockKind.Continue or BlockKind.Repeat
        or BlockKind.Parallel or BlockKind.Cleanup or BlockKind.Inspection);

    // Both the inspector and the compiler see only the current scope and its enclosing containers.
    public static bool Accepts(Block b, Block input, IReadOnlyCollection<string> scope)
    {
        if (!HasInput(b.Kind) || !scope.Contains(input.Parent) || input.Wave != WaveInput(b.Kind)) return false;
        if (b.Kind == BlockKind.Call) return input.Kind == BlockKind.Group && !scope.Contains(input.Id);
        if (!input.HasOutput || input.Loop && !scope.Contains(input.Id)) return false;
        return b.Kind switch
        {
            BlockKind.IfFail or BlockKind.IfPass => input.Judge,
            BlockKind.ConvertUnit => ScalarMath.Factor(input.Unit, b.Unit) != null,
            BlockKind.Check or BlockKind.Supply or BlockKind.Load or BlockKind.Gain or BlockKind.Report or BlockKind.Absolute
                or BlockKind.IfInside or BlockKind.IfOutside => b.Unit == input.Unit,
            _ => true
        };
    }

    public static Block[] Candidates(VisualProject project, Block target)
    {
        var scope = new HashSet<string> { "", target.Parent };
        var prior = project.Blocks.TakeWhile(b => b.Id != target.Id).ToArray();
        foreach (var b in prior.Reverse())
            if (scope.Contains(b.Id)) scope.Add(b.Parent);
        return prior.Where(b => Accepts(target, b, scope)).ToArray();
    }

    // One second at 64 Hz, four full periods. The capture amplitude is in volts.
    internal static double[] Capture(double amplitude) =>
        Enumerable.Range(0, 64).Select(i => amplitude * Math.Sin(Math.Tau * 4 * i / 64)).ToArray();

    internal static double[] Filter(double[] values) => values.Select((x, i) =>
        (values[(i + values.Length - 1) % values.Length] + x + values[(i + 1) % values.Length]) / 3).ToArray();

    internal static double Measure(BlockKind kind, double[] samples)
    {
        if (kind == BlockKind.StdDev)
        {
            double mean = samples.Average();
            return Math.Sqrt(samples.Average(x => (x - mean) * (x - mean)));
        }
        return kind switch
        {
            BlockKind.Rms => Math.Sqrt(samples.Average(x => x * x)),
            BlockKind.Span => samples.Max() - samples.Min(),
            BlockKind.Spectrum => PeakFrequency(samples),
            BlockKind.Minimum => samples.Min(), BlockKind.Maximum => samples.Max(),
            BlockKind.Mean => samples.Average(),
            _ => throw new InvalidDataException("不支持的波形分析")
        };
    }

    internal static double[]? Preview(VisualProject project, Block selected)
    {
        int filters = 0;
        var node = selected;
        var disabled = project.DisabledSteps();
        while (node.Kind != BlockKind.Capture)
        {
            if (disabled.Contains(node.Id) || !WaveInput(node.Kind) || node.Input == "") return null;
            if (node.Kind == BlockKind.Filter) filters++;
            node = project.Blocks.Single(x => x.Id == node.Input);
        }
        if (disabled.Contains(node.Id)) return null;
        var samples = Capture(node.Value);
        for (int i = 0; i < filters; ++i) samples = Filter(samples);
        return samples;
    }

    internal static double PeakFrequency(double[] values)
    {
        double peak = 0;
        int bin = 0;
        for (int k = 1; k <= values.Length / 2; k++)
        {
            double x = 0, y = 0;
            for (int i = 0; i < values.Length; i++)
            {
                double angle = Math.Tau * k * i / values.Length;
                x += values[i] * Math.Cos(angle);
                y += values[i] * Math.Sin(angle);
            }
            double power = x * x + y * y;
            if (power > peak) { peak = power; bin = k; }
        }
        return bin;
    }
}
