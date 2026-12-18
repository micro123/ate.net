namespace Ate.Visual;

internal sealed record VisualBreakpoint(int Comparison, double Threshold)
{
    internal bool Matches(double value) => Comparison switch
    {
        0 => true, 1 => value >= Threshold, 2 => value <= Threshold, 3 => value > Threshold,
        4 => value < Threshold, _ => false
    };

    internal bool Valid(Block block) => Comparison is >= 0 and <= 4 && double.IsFinite(Threshold) &&
        (Comparison == 0 || block.Loop || block.Input != "");
}

internal sealed record PublishedDebug(Guid Batch, Guid DebugId, string PackageId);
