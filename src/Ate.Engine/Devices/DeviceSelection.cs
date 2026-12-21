using Ate.DeviceSdk;
using Ate.Visual;

namespace Ate.Devices;

internal static class DeviceSelection
{
    internal static IEnumerable<Block> References(VisualProject project, DeviceRole role, int slot) =>
        project.Blocks.Where(b => b.Kind == BlockKind.Device && b.Device == role.Id && b.Value == slot &&
            role.Driver.Domain.Resolve(b.Action) is { WaveSlot:true, Input:not null });

    // A slot number is local to a role. A previous selection never grants permission to
    // substitute another role's contents, even when both dropdowns display the same number.
    internal static void CheckRebind(VisualProject previous, VisualProject next)
    {
        if (previous.DeviceRoles == null || !previous.DeviceRoles.Any(r => r.Waveforms != null)) return;
        var banks = previous.DeviceRoles.Where(r => r.Waveforms != null).ToDictionary(r => r.Id);
        var targets = next.Blocks.Where(b => b.Kind == BlockKind.Device).ToDictionary(b => b.Id);
        foreach (var source in previous.Blocks)
        {
            if (source.Kind != BlockKind.Device || source.Value == 0 ||
                !targets.TryGetValue(source.Id, out var step) || step.Device == source.Device ||
                !banks.TryGetValue(source.Device,out var role) ||
                role.Driver.Domain.Resolve(source.Action) is not { WaveSlot:true, Input:not null }) continue;
            var wave = role.Waveforms!.Single(w => w.Slot == source.Value);
            var other = next.DeviceRoles?.FirstOrDefault(r => r.Id == step.Device);
            if (step.Value != wave.Slot || other?.Waveforms?.FirstOrDefault(w => w.Slot == wave.Slot)?.Digest != wave.Digest)
                throw new InvalidDataException($"步骤 {step.Id} 的槽 {wave.Slot} 在目标角色中缺失或内容不同，请先切回正弦再改绑。");
        }
    }

    internal static void CheckRoles(VisualProject project)
    {
        int total = 0;
        foreach (var role in project.DeviceRoles!)
        {
            if (role.Waveforms is { } waves)
            {
                var limit = role.Driver.Domain.MaxWaveSlot;
                if (waves.Length == 0 || waves.Length > limit || waves.Any(w => w == null || w.Slot > limit) ||
                    waves.DistinctBy(w => w.Slot).Count() != waves.Length)
                    throw new InvalidDataException($"角色 {role.Id} 的波形槽不存在、越界或重复。");
                total += waves.Sum(w => w.Samples.Length);
                if (total > PeriodicWave.MaxProjectSamples)
                    throw new InvalidDataException($"单个工程的任意波总点数不能超过 {PeriodicWave.MaxProjectSamples}。");
            }
            CheckSteps(project, role, role.Link);
        }
    }

    internal static void CheckSteps(VisualProject project, DeviceRole role, SimulationLink link)
    {
        var domain = role.Driver.Domain;
        var model = domain.Capabilities(link);
        if (domain.ReaderVersion < 6) return;
        var disabled = project.DisabledSteps();
        foreach (var step in project.Blocks.Where(b => b.Kind == BlockKind.Device && b.Device == role.Id))
        {
            var method = domain.Resolve(step.Action);
            try
            {
                if (method.WaveSlot && method.Input != null &&
                    (step.Input.Length != 0 || step.Value != 0 && role.Waveforms?.Any(w => w.Slot == step.Value) != true))
                    throw new InvalidDataException("选波步骤必须指定正弦或本角色已保存的固定波形槽。");
                if (disabled.Contains(step.Id)) continue;
                var allowed = model?.Require(method.Method.Name);
                if (method.Input == null) continue;
                void Check(double value)
                {
                    method.CheckValue(value);
                    allowed?.Check(value);
                }
                if (step.Input.Length == 0) Check(step.Value);
                else if (method.Options != null ||
                    allowed != null && (allowed.Minimum != method.Minimum || allowed.Maximum != method.Maximum))
                {
                    var source = project.Blocks.FirstOrDefault(b => b.Id == step.Input);
                    if (source?.Kind == BlockKind.Constant) Check(source.Value);
                    else if (source?.Kind == BlockKind.Sweep)
                        foreach (var number in VisualRun.CheckParameters(source)) Check(number);
                    else throw new InvalidDataException("当前型号限制输入值，请选择固定值、常量或直接扫描变量。");
                }
            }
            catch (InvalidDataException e)
            {
                throw new InvalidDataException($"角色 {role.Id} {model?.Title} · {step.Title}（{step.Id}）  {e.Message}", e);
            }
        }
    }
}
