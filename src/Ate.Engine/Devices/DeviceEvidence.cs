using Ate.DeviceSdk;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Devices;

// Only these verified public fields may leave the run folder. Inputs, driver code and slot tables stay local.
internal static class DeviceEvidence
{
    internal static readonly (string Name, OutputKind Kind)[] Public =
    [
        ("deviceModel",OutputKind.Identifier), ("capabilitiesDigest",OutputKind.Identifier),
        ("excitationRole",OutputKind.Identifier), ("excitationModel",OutputKind.Identifier),
        ("waveSlot",OutputKind.Number), ("waveDigest",OutputKind.Identifier), ("excitationEnabled",OutputKind.Boolean)
    ];

    internal static IEnumerable<TestParameter> Ports() => Public.Select(p => new TestParameter(p.Name,
        p.Kind == OutputKind.Number ? TestValueKind.Number :
        p.Kind == OutputKind.Boolean ? TestValueKind.Boolean : TestValueKind.Text, false));

    internal static void Record(Dictionary<string,TestValue> output, ModelCapabilities? model, DeviceExcitation? signal)
    {
        if (model != null)
        {
            output["deviceModel"] = TestValue.String(model.Id);
            output["capabilitiesDigest"] = TestValue.String(model.Digest);
        }
        if (signal is not { HasSlots:true }) return;
        output["excitationRole"] = TestValue.String(signal.Role);
        if (signal.Model != null) output["excitationModel"] = TestValue.String(signal.Model);
        output["waveSlot"] = TestValue.Numeric(signal.Slot);
        output["waveDigest"] = TestValue.String(signal.Wave?.Digest ?? PeriodicWave.Sine);
        output["excitationEnabled"] = TestValue.Bool(signal.Enabled);
    }

    internal static void Verify(VisualProject project, StationProfile? profile, TestRunResult run)
    {
        var plan = StationPlan.For(project, profile);
        var roles = project.DeviceRoles!.ToDictionary(r => r.Id);
        if (!plan.Ids.Contains(run.StationId)) throw new InvalidDataException("运行工位不在配置中。");
        ModelCapabilities? Model(DeviceRole role) => role.Driver.Domain.Capabilities(
            plan.Port(run.StationId, role.Id)?.Connection ?? role.Link);
        var nodes = project.Blocks.ToDictionary(n => n.Id);
        foreach (var step in run.Steps.Where(s => s.State == TestStepState.Completed))
        {
            var outputs = step.Outputs;
            if (outputs.GetValueOrDefault("node")?.Text is not { } id ||
                !nodes.TryGetValue(id, out var node) || node.Kind != BlockKind.Device) continue;
            var device = roles[node.Device];
            var op = device.Driver.Domain.Resolve(node.Action);
            var model = Model(device);
            DeviceRole? source = op.WaveSlot ? device : op.Acquisition == null ? null :
                roles.Values.SingleOrDefault(r => r.Driver.Domain.MaxWaveSlot > 0);
            if (outputs.GetValueOrDefault("deviceModel")?.Text != model?.Id ||
                outputs.GetValueOrDefault("capabilitiesDigest")?.Text != model?.Digest ||
                outputs.GetValueOrDefault("driverDigest")?.Text != device.Driver.Digest ||
                outputs.GetValueOrDefault("method")?.Text != op.Method.Name)
                throw new InvalidDataException("设备型号、方法或驱动摘要不一致。");
            model?.Check(op.Method.Name, op.Input == null ? null : outputs["deviceInput"].Number);
            if (source == null)
            {
                if (Public.Skip(2).Any(field => outputs.ContainsKey(field.Name)))
                    throw new InvalidDataException("未绑定波形的动作带有激励证据。");
                continue;
            }
            var slot = outputs["waveSlot"].Number;
            if (!double.IsInteger(slot) || slot < 0 || slot > source.Driver.Domain.MaxWaveSlot ||
                outputs["excitationRole"].Text != source.Id ||
                outputs.GetValueOrDefault("excitationModel")?.Text != Model(source)?.Id ||
                outputs["excitationEnabled"].Kind != TestValueKind.Boolean ||
                op.WaveSlot && (op.Input == null ? outputs["value"].Number != slot : node.Value != slot) ||
                op.Acquisition != null && outputs["wave"].Kind != TestValueKind.Artifact)
                throw new InvalidDataException("激励角色、波形槽或实际调用记录不符。");
            var digest = slot == 0 ? PeriodicWave.Sine : source.Waveforms?.SingleOrDefault(w => w.Slot == slot)?.Digest;
            if (digest == null || digest != outputs["waveDigest"].Text)
                throw new InvalidDataException("激励波形与工程快照不符。");
        }
    }
}
