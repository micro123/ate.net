using Ate.Visual;
using Ate.Scripts;
using Ate.Devices;
using Ate.DeviceSdk;

namespace Ate.Components;

// A template contains no installation paths, driver grants, operator approvals or station profile.
public sealed record ProgramBlueprint(TestEnvironment Environment, ProductFlow Flow, Instrument[] Devices, Spec[] Specs)
{
    public string FaultStation { get; init; } = "D";
    public int? TimeoutMinutes { get; init; }

    public static ComponentLibrary Export(VisualProject project,string id,int version)
    {
        project.Validate();
        if(project.Program is not {} program || program.Items.Length==0 || program.Items.Any(m=>m.Library!=null) ||
            project.DeviceRoles!=null || project.Pcs!=null || project.Tables!=null || project.Inspections!=null ||
            project.HasPanel || project.Model!="DC5" || project.Nominal!=5.01 || project.Resistance!=0.03 ||
            project.Operator!=OperatorPlan.Default && !LibraryFile.Encode(project.Operator).AsSpan().SequenceEqual(LibraryFile.Encode(OperatorPlan.Default)))
            throw new InvalidDataException("模板导出需要本地测试项、普通模拟仪器和默认产品与操作设置");
        var dependencies=(project.Libraries??[]).Select(l=>l.Content).ToArray();
        var library=new ComponentLibrary(id,version,project.Name,[])
        {
            Methods=program.Items, Dependencies=[..dependencies.Select(d=>d.Pin())],
            Blueprint=new(program.Environment,program.Flow,project.Devices,project.Specs)
            { FaultStation=project.FaultStation,TimeoutMinutes=project.TimeoutMinutes }
        };
        _=Create(project.Name,library,dependencies);
        return LibraryFile.Snapshot(library).Content;
    }

    public static VisualProject Create(string name,ComponentLibrary library,params ComponentLibrary[] dependencies)
    {
        var project=new VisualProject(name,[]).Reference([library,..dependencies]);
        var locked=project.Libraries!.Single(l=>l.Pin.Id==library.Id).Content;
        var template=locked.Blueprint ?? throw new InvalidDataException("未声明工程模板");
        var program=new TestProgram(template.Environment,template.Flow,
            [..locked.Methods!.Select(m=>m with {Library=locked.Id})]);
        var result=program.Apply(project with { Devices=template.Devices,Specs=template.Specs,
            FaultStation=template.FaultStation,TimeoutMinutes=template.TimeoutMinutes });
        ComponentRules.CheckCalls(result);
        return result;
    }
}

public sealed record CapabilityStatus(string Kind,string Identity,string Description,bool Available=true);

public static class ProgramCapabilities
{
    internal static string DescribeLeases(DeviceRole role, SimulationLink link)
    {
        var grant = role.Driver.Domain.Leases(role.Driver, link);
        if (grant == null) return "仅整程独占，未核准分时";
        var scopes = new List<string>();
        if (grant.Supports(DeviceLeaseScope.Operation)) scopes.Add("单次操作");
        if (grant.Supports(DeviceLeaseScope.Item)) scopes.Add("测试项");
        string channels = grant.IndependentChannels == 0 ? "仅整机" : $"最多 {grant.IndependentChannels} 个独立通道";
        string handover = grant.Restore.IsEmpty ? "只读免复位" : "交接时恢复并回读 " +
            string.Join("、", grant.Restore.Select(r => FormattableString.Invariant($"{r.Write} → {r.Read}={r.Initial:R}")));
        if (grant.Output is {} state)
            handover = $"先关断 {state.Disable} 并确认 {state.Status}" +
                (state.Setpoint!=null ? "，设定清零并复核" : grant.Restore.IsEmpty ? "" : "，"+handover);
        var prefix = role.Driver.RequestLeases ? "申请范围（须本机核准） · " : "";
        return prefix + $"{string.Join("或", scopes)} · {channels} · 整机串行通信 · {handover} · 异常隔离整机" +
            (grant.PassiveReads.IsEmpty ? "" : " · "+string.Join("、", grant.PassiveReads));
    }

    // Static inspection never instantiates algorithms or connects devices.
    public static CapabilityStatus[] Inspect(VisualProject project)
    {
        project.Validate();
        var result=new List<CapabilityStatus>();
        var catalog=DomainCatalog.Current;
        if(catalog.Error!=null) result.Add(new("目录","安装",catalog.Error,false));
        var disabled=project.DisabledSteps();
        var calls=project.Blocks.Where(b=>b.Component!=null && !disabled.Contains(b.Id))
            .Select(b=>b.Component!).Select(c=>(c.Package,c.Node)).ToHashSet();
        foreach(var item in project.Libraries??[])
        {
            result.Add(new("库",item.Pin.ToString(),"工程快照 "+item.Pin.Digest[..12]));
            result.Add(new("桌面",item.Pin.Id,catalog.Find(item.Pin)?.Roles??"未安装专用模块，可用通用视图"));
            foreach(var tool in item.Content.Nodes.Where(n=>n.Public))
                result.Add(new("工具",item.Pin.Id+"."+tool.Key,tool.Title+
                    (calls.Contains((item.Pin.Id,tool.Key))?" · 当前入口使用":" · 可选")));
        }
        foreach(var method in project.Program?.Items??[])
            result.Add(new("测试项",method.Id+" v"+method.Version,method.Library??"工程内"));
        foreach(var role in project.DeviceRoles??[])
        {
            var d=role.Driver;
            try
            {
                DeviceHost.Current.Authorize([d], project.Program?.Environment.Segmented == true);
                result.Add(new("设备",role.Id,d.Id+"@"+d.Version+" · 本机已授权"));
                result.Add(new("占用能力",role.Id,DescribeLeases(role,role.Link)));
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
            { result.Add(new("设备",role.Id,e.Message,false)); }
        }
        try
        {
            foreach(var module in ExtensionStore.Verify(project))
                result.Add(new("算法",module.Key,"运行模块已核对"));
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        { result.Add(new("算法","当前入口",e.Message,false)); }
        if(project.Program is {} p) result.Add(new("入口",p.Flow.Title,"Visual/"+project.Schema));
        return result.ToArray();
    }
}
