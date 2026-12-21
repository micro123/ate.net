namespace Ate.Visual;

internal sealed record VisualBreakpoint(int Comparison, double Threshold)
{
    internal bool Matches(double value) => Comparison switch
    {
        0 => true, 1 => value >= Threshold, 2 => value <= Threshold, 3 => value > Threshold,
        4 => value < Threshold, _ => false
    };

    // NativeStep reports a loop point, a connected value or the instruction's
    // argument before execution. Only expose arguments used as numeric settings.
    internal static bool HasScalarInput(VisualProject project, Block block)
    {
        if (block.Loop) return true;
        if (block.Input != "") return !Signals.WaveInput(block.Kind) && block.Kind != BlockKind.Call;
        return block.Kind switch
        {
            BlockKind.Supply or BlockKind.Load or BlockKind.Wait or BlockKind.Constant or BlockKind.Note => true,
            BlockKind.Panel => block.Panel?.Operation == PanelOperation.Enter,
            BlockKind.Device => project.DeviceRoles!.Single(r => r.Id == block.Device)
                .Driver.Domain.Resolve(block.Action).Input != null,
            _ => false
        };
    }

    internal bool Valid(VisualProject project, Block block) => Comparison is >= 0 and <= 4 && double.IsFinite(Threshold) &&
        (Comparison == 0 || HasScalarInput(project, block));
}

internal sealed record PublishedDebug(Guid Batch, Guid DebugId, string PackageId);

// Addresses refer to the bounded, expanded program. The same source block can
// run under many different callers and at many distinct loop positions.
internal enum VisualStep { Continue, Into, Over, Out }

internal sealed record VisualPosition(int Index, int After, int? Return, string[] Parents)
{
    internal int? Next(VisualStep step) => step switch
    {
        VisualStep.Continue => null,
        VisualStep.Into => 0,
        VisualStep.Over => After,
        VisualStep.Out => Return ?? throw new InvalidOperationException("当前已在最外层。"),
        _ => throw new ArgumentOutOfRangeException(nameof(step))
    };

    internal bool ShouldPause(int? next, bool breakpoint) => breakpoint || next != null && Index >= next;
}
