namespace Ate.Visual;

public static class Signals
{
    public static bool WaveInput(BlockKind kind) => kind is BlockKind.Filter or BlockKind.Rms or BlockKind.Span or BlockKind.Spectrum;
    public static bool HasInput(BlockKind kind) => kind is not (BlockKind.Capture or BlockKind.Group or BlockKind.Break or
        BlockKind.Wait or BlockKind.Read or BlockKind.Sweep or BlockKind.Retest);

    public static void Check(Block b, Block? input, bool complete)
    {
        if (input == null)
        {
            if (complete && (WaveInput(b.Kind) || b.Kind == BlockKind.Gain))
                throw new InvalidDataException(b.Title + " 缺少输入");
            return;
        }
        if (!HasInput(b.Kind) || input.Wave != WaveInput(b.Kind) ||
            input.Kind is BlockKind.Group or BlockKind.IfFail or BlockKind.IfPass or BlockKind.Break ||
            b.Kind is BlockKind.IfFail or BlockKind.IfPass && !input.Judge ||
            b.Kind is BlockKind.Check or BlockKind.Supply or BlockKind.Load or BlockKind.Gain && input.Unit != b.Unit)
            throw new InvalidDataException(b.Title + " 数据类型或单位不匹配");
    }

    // One second at 64 Hz, four full periods. The capture amplitude is in volts.
    internal static double[] Capture(double amplitude) =>
        Enumerable.Range(0, 64).Select(i => amplitude * Math.Sin(Math.Tau * 4 * i / 64)).ToArray();

    internal static double[] Filter(double[] values) => values.Select((x, i) =>
        (values[(i + values.Length - 1) % values.Length] + x + values[(i + 1) % values.Length]) / 3).ToArray();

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
