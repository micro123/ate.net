using System.Buffers.Binary;
using SimpleSharp.TestEngine;

namespace Ate.Visual;

internal sealed record PanelImage(string Title, string Control, Guid Artifact, byte[] Png)
{
    internal static PanelImage[] Read(TestDataStore data, TestRunResult run, VisualProject project)
    {
        var disabled = project.DisabledSteps();
        var controls = project.Blocks.Where(b => b.Panel != null && !disabled.Contains(b.Id)).ToArray();
        PanelActions.CheckSequence(project, project.Blocks.Where(b => !disabled.Contains(b.Id)).ToArray());
        var actual = run.Steps.Where(s => s.State == TestStepState.Completed && s.Outputs.ContainsKey("panelAction")).ToArray();
        if (run.StationId != "A" || actual.Length > controls.Length ||
            run.State == TestRunState.Completed && (actual.Length != controls.Length || run.Callbacks?.Count(c =>
                c.Invocation.StepPath == "cleanup/panel.close" && c.Returned && c.Safety == TestCallbackSafety.SafeRetired &&
                c.RegisteredBy?.InvocationId == actual[0].Invocation.InvocationId) != 1))
            throw new InvalidDataException("面板调用序列或退场记录不完整。");
        var files = new List<PanelImage>();
        var digest = run.Inputs.GetValueOrDefault("panelDigest")?.Text;
        if (digest is not { Length:64 } || !digest.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("运行票缺少面板安装摘要。");
        for (int i = 0; i < actual.Length; i++)
        {
            var step = actual[i];
            var values = step.Outputs;
            var block = controls[i];
            var action = block.Panel!;
            if (values["panelDigest"].Text != digest ||
                step.Invocation.StationRunId != run.StationRunId || values["panelTarget"].Text != action.Target ||
                values["panelAction"].Text != action.Operation.ToString() || values["panelControl"].Text != action.Control ||
                values["node"].Text != block.Id || values["unit"].Text != block.Unit ||
                values.ContainsKey("value") != block.HasOutput || values.ContainsKey("panelInput") != (action.Operation == PanelOperation.Enter) ||
                values.ContainsKey("screenshot") != (action.Operation == PanelOperation.Screenshot))
                throw new InvalidDataException("面板调用与冻结工程不一致。");
            if (action.Operation == PanelOperation.Enter)
            {
                double expected = block.Value;
                if (block.Input.Length > 0)
                {
                    var upstream = run.Steps.TakeWhile(s => s.Invocation.InvocationId != step.Invocation.InvocationId)
                        .LastOrDefault(s => s.State == TestStepState.Completed && s.Outputs.GetValueOrDefault("node")?.Text == block.Input);
                    if (upstream == null || upstream.Invocation.StationRunId != run.StationRunId ||
                        upstream.Outputs.GetValueOrDefault("unit")?.Text != block.Unit ||
                        upstream.Outputs.GetValueOrDefault("value") is not { Kind:TestValueKind.Number } source)
                        throw new InvalidDataException("面板输入缺少同一运行的有效上游读数。");
                    expected = source.Number;
                    var producer = project.Blocks.Single(b => b.Id == block.Input);
                    if (producer.Kind == BlockKind.Constant && producer.Value != expected)
                        throw new InvalidDataException("面板输入与冻结常量不符。");
                }
                PanelActions.CheckInput(expected);
                if (!values["panelInput"].Equals(TestValue.Numeric(expected)))
                    throw new InvalidDataException("面板输入与实际设定不符。");
            }
            if (action.Operation != PanelOperation.Screenshot) continue;
            var output = values["screenshot"];
            if (output.Kind != TestValueKind.Artifact || !Guid.TryParse(output.Text, out var id)) throw new InvalidDataException();
            using var reader = data.OpenArtifact(id);
            var file = reader.Artifact;
            var descriptor = file.Descriptor;
            if (file is not { State: TestArtifactState.Committed, PendingPin: false } ||
                descriptor is not { Required: true, Kind: TestDataKind.Screenshot, Source: "ApplicationView", Format: "png" } ||
                descriptor.StationRunId != run.StationRunId || descriptor.Invocation != step.Invocation ||
                descriptor.Name != action.Control || descriptor.Metadata is not { } meta ||
                meta["snapshotVersion"].Text != $"dc-panel/1/{digest}/{action.Control}" ||
                reader.Stream.Length is < 33 or > 2 * 1024 * 1024)
                throw new InvalidDataException("面板图像与调用不匹配。");
            var png = new byte[reader.Stream.Length];
            reader.Stream.ReadExactly(png);
            var width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16));
            var height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
            if (!png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
                !png.AsSpan(12, 4).SequenceEqual("IHDR"u8) || width is < 1 or > 4096 || height is < 1 or > 2048 ||
                meta["width"].Number != width || meta["height"].Number != height)
                throw new InvalidDataException("面板图像尺寸或内容不匹配。");
            files.Add(new(block.Title, action.Control, id, png));
        }
        return [..files];
    }
}
