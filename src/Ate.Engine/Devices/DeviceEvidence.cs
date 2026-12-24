using Ate.DeviceSdk;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Devices;

// Only these verified public fields may leave the run folder. Inputs, driver code and slot tables stay local.
internal static class DeviceEvidence
{
    private static readonly (string Name, OutputKind Kind)[] Excitation =
    [
        ("excitationRole",OutputKind.Identifier), ("excitationModel",OutputKind.Identifier),
        ("waveSlot",OutputKind.Number), ("waveDigest",OutputKind.Identifier), ("excitationEnabled",OutputKind.Boolean)
    ];
    internal static readonly (string Name, OutputKind Kind)[] Public =
        [("deviceModel",OutputKind.Identifier), ("capabilitiesDigest",OutputKind.Identifier),
            ("compositeMethod",OutputKind.Identifier), ("compositeDriverDigest",OutputKind.Identifier), ..Excitation];

    internal static IEnumerable<TestParameter> Ports(bool composite) => Public
        .Where(p => composite || p.Name is not ("compositeMethod" or "compositeDriverDigest")).Select(p => new TestParameter(p.Name,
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
        var contracts = (project.Composition?.Models??[]).ToDictionary(m=>m.Model,m=>new CompositeContract(m));
        var roles = (project.DeviceRoles??[]).ToDictionary(r => r.Id);
        var layout = project.Program?.Expand();
        if (!plan.Ids.Contains(run.StationId)) throw new InvalidDataException("运行工位不在配置中。");
        ModelCapabilities? Model(DeviceRole role) => role.Driver.Domain.Capabilities(
            plan.Port(run.StationId, role.Id)?.Connection ?? role.Link);
        var nodes = project.Blocks.ToDictionary(n => n.Id);
        foreach (var step in run.Steps.Where(s => s.State == TestStepState.Completed))
        {
            var outputs = step.Outputs;
            if (outputs.GetValueOrDefault("node")?.Text is not { } id ||
                !nodes.TryGetValue(id, out var node) || node.Kind != BlockKind.Device)
            {
                if (Public.Any(field => outputs.ContainsKey(field.Name)))
                    throw new InvalidDataException("设备证据缺少对应的设备步骤。");
                continue;
            }
            bool Matches(string name,string? expected) => expected == null ? !outputs.ContainsKey(name) :
                outputs.GetValueOrDefault(name) is { Kind:TestValueKind.Text } v && v.Text == expected;
            double Number(string name) => outputs.GetValueOrDefault(name) is { Kind:TestValueKind.Number } v ?
                v.Number : throw new InvalidDataException($"步骤 {id} 缺少数值证据 {name}。");
            var device = roles[node.Device];
            var op = device.Driver.Domain.Resolve(node.Action);
            if (node.Settings != null && !node.Settings.Equals(outputs.GetValueOrDefault("deviceArguments")))
                throw new InvalidDataException($"步骤 {id} 的设备参数与工程快照不符。");
            var model = Model(device);
            DeviceRole? source = op.WaveSlot ? device : op.Acquisition == null ? null :
                roles.Values.SingleOrDefault(r => r.Driver.Domain.MaxWaveSlot > 0);
            var composite = project.Composition?.Find(device.Id);
            var port = plan.Port(run.StationId,device.Id);
            var compositeMethod = composite == null ? null : CompositeContract.Export(port!.Channel,
                DeviceHost.Current.CompositeFunction(device.Driver), op.Method.Name);
            var api = composite==null ? null : contracts[composite.Model];
            var capabilities = api?.CapabilitiesDigest ?? model?.Digest;
            if (composite != null && (!Matches("channel",port!.Channel) || !Matches("resource",port.Resource)) ||
                !Matches("compositeDriverDigest",api?.DriverDigest) ||
                !Matches("compositeMethod",compositeMethod) || !Matches("deviceModel",composite?.Model ?? model?.Id) || !Matches("capabilitiesDigest",capabilities) ||
                !Matches("driverDigest",device.Driver.Digest) || !Matches("method",op.Method.Name))
                throw new InvalidDataException("设备型号、方法或驱动摘要不一致。");
            double? input = op.Input == null ? null : Number("deviceInput");
            if (input is double argument)
            {
                op.CheckValue(argument);
                project.Composition?.Point(device.Id)?.CheckArgument(op.Method.Name,argument);
                if (node.Input.Length == 0 && layout?.Operations[id].Step?.Expression is not { Length:>0 } && node.Value != argument)
                    throw new InvalidDataException($"步骤 {id} 的固定输入与工程快照不符。");
            }
            model?.Check(op.Method.Name,input);
            if (source == null)
            {
                if (Excitation.Any(field => outputs.ContainsKey(field.Name)))
                    throw new InvalidDataException("未绑定波形的动作带有激励证据。");
                continue;
            }
            var slot = Number("waveSlot");
            if (!double.IsInteger(slot) || slot < 0 || slot > source.Driver.Domain.MaxWaveSlot ||
                !Matches("excitationRole",source.Id) || !Matches("excitationModel",Model(source)?.Id) ||
                outputs.GetValueOrDefault("excitationEnabled")?.Kind != TestValueKind.Boolean ||
                op.WaveSlot && (input ?? Number("value")) != slot ||
                op.Acquisition != null && outputs.GetValueOrDefault("wave")?.Kind != TestValueKind.Artifact)
                throw new InvalidDataException("激励角色、波形槽或实际调用记录不符。");
            if (slot != 0)
            {
                var writer = source.Driver.Domain.Primitives.Single(p => p.WaveSlot && p.Input != null);
                Model(source)?.Check(writer.Method.Name,slot);
            }
            var digest = slot == 0 ? PeriodicWave.Sine : source.Waveforms?.SingleOrDefault(w => w.Slot == slot)?.Digest;
            if (digest == null || !Matches("waveDigest",digest))
                throw new InvalidDataException("激励波形与工程快照不符。");
        }
    }
}
