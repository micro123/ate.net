using Ate.Devices;
using Ate.Extensions;
using Ate.Visual;

namespace Ate.Simulation;

internal static class DeviceAuthor
{
    internal static string[] Errors(DeviceCatalog catalog, DeviceDriver driver, bool segmented = false)
    {
        var problems = new List<string>();
        foreach (var audience in new[] { DeviceAudience.Studio, DeviceAudience.Runner })
        {
            try { catalog.Authorize(driver, audience, segmented); }
            catch (InvalidDataException e) { problems.Add(audience + " · " + e.Message); }
        }
        return [..problems];
    }

    internal static DeviceDriver[] Drivers(DeviceCatalog catalog, DeviceDomain domain)
    {
        var embedded = domain.Languages.Where(_ => domain.Definition == null).Select(language => SimulationRuntime.Driver(domain, language))
            .Where(d => !DeviceModules.Dependencies(d).Any(catalog.Disabled.Contains));
        return [..embedded, ..catalog.Available(DeviceAudience.Studio).Where(d => d.Interface == domain.Contract.Identity)];
    }

    internal static string Suggest(VisualProject project, DeviceDomain domain)
    {
        string name = domain == SimulationRuntime.Source ? "supply" :
            domain == SimulationRuntime.Temperature ? "probe" : SimulationRuntime.Template(domain);
        var used = project.Devices.Select(d => d.Id).Concat((project.DeviceRoles ?? []).Select(r => r.Id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!used.Contains(name)) return name;
        int number = 2;
        while (used.Contains(name + number)) number++;
        return name + number;
    }

    internal static VisualProject Change(VisualProject project, string? original, DeviceRole? replacement,
        bool updateReferences = false)
    {
        var roles = (project.DeviceRoles ?? []).ToList();
        var blocks = project.Blocks;
        if (original == null) roles.Add(replacement ?? throw new InvalidDataException("缺少新设备。"));
        else
        {
            int index = roles.FindIndex(r => r.Id == original);
            if (index < 0) throw new InvalidDataException("工程已更改，请重新选择角色。");
            if (replacement == null)
            {
                if (roles[index].Waveforms != null)
                    throw new InvalidDataException("请先在任意波编辑器中清空这个角色的波形。");
                if (blocks.Any(b => b.Kind == BlockKind.Device && b.Device == original))
                    throw new InvalidDataException("请先删除或改绑引用此角色的步骤。");
                roles.RemoveAt(index);
            }
            else
            {
                if (replacement.Driver.Interface != roles[index].Driver.Interface ||
                    replacement.Driver.Domain.ContractDigest != roles[index].Driver.Domain.ContractDigest)
                    throw new InvalidDataException("驱动与原角色接口不一致。");
                roles[index] = replacement with { Waveforms = roles[index].Waveforms };
                if (original != replacement.Id) blocks = blocks.Select(b => b.Kind == BlockKind.Device && b.Device == original
                    ? b with { Device = replacement.Id } : b).ToArray();
            }
        }
        if (updateReferences && replacement != null)
        {
            for (int i = 0; i < roles.Count; i++)
            {
                var role = roles[i];
                if (role.Driver.Id != replacement.Driver.Id) continue;
                if (role.Driver.Interface != replacement.Driver.Interface ||
                    role.Driver.Domain.ContractDigest != replacement.Driver.Domain.ContractDigest)
                    throw new InvalidDataException("同名驱动版本的接口不同，请先核对使用该驱动的角色。");
                roles[i] = role with { Driver = replacement.Driver };
            }
        }
        var setup=project.Composition;
        if (setup!=null && original!=null && original!=replacement?.Id)
        {
            if (replacement==null && (setup.Find(original)!=null || setup.Requirements.Any(r=>r.Roles.Contains(original))))
                throw new InvalidDataException("请先在组合设备中解除该角色的绑定和使用关系。");
            setup=setup with
            {
                Bindings=[..setup.Bindings.Select(b=>b.Role==original ? b with {Role=replacement!.Id} : b)],
                Requirements=[..setup.Requirements.Select(r=>r with {
                    Roles=[..r.Roles.Select(id=>id==original ? replacement!.Id : id)] })],
                Points=[..setup.Points.Where(p=>p.Role!=original || replacement!=null)
                    .Select(p=>p.Role==original ? p with {Role=replacement!.Id} : p)]
            };
            if (setup.Models.Length+setup.Requirements.Length+setup.Points.Length==0) setup=null;
        }
        var updated = (project with { Blocks = blocks, DeviceRoles = roles.Count == 0 ? null : [..roles],
            Composition=setup }).WithSchema();
        updated.Validate();
        return updated;
    }

    internal static VisualProject FromDraft(DriverDraft draft)
    {
        var blank = new VisualProject("DeviceCheck", []) { FaultStation = "" };
        var role = new DeviceRole(Suggest(blank, draft.Domain), draft.Check(), draft.Link);
        if (draft.Primitive is { WaveSlot:true, Input:not null } && draft.Input != 0)
            throw new InvalidDataException("试选槽号不包含工程波形。请先在设备角色中绑定任意波，或从正弦槽 0 开始。");
        var method = draft.Primitive.Block("invoke", role.Id) with { Value = draft.Input, Settings = draft.Settings };
        // Keep the selected operation intact. A write-only method needs a separate, real reading for a report.
        List<Block> steps = [method];
        if (!method.HasOutput) steps.Add(draft.Domain.Available(draft.Link).First(m => m.Output != null).Block("read", role.Id));
        if (steps[^1].Wave) steps.Add(new("rms", BlockKind.Rms, "波形有效值", Input:steps[^1].Id, Unit:steps[^1].Unit));
        var result = steps[^1];
        steps.Add(new("report", BlockKind.Report, result.Title + " · 调试记录", Input:result.Id, Unit:result.Unit));
        return Change(blank, null, role) with { Blocks = [..steps] };
    }
}
