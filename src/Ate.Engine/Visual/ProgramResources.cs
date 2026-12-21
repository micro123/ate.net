using System.Text.Json.Serialization;
using static Ate.Visual.ProgramRules;

namespace Ate.Visual;

[JsonConverter(typeof(JsonStringEnumConverter<ResourceLifetime>))]
public enum ResourceLifetime { Operation, Item, Run, Shared }

public sealed record ResourceRule(string Role, ResourceLifetime Lifetime, double Setpoint=0,
    bool HoldUntilClose=false, bool IsolatedWiring=false, string Group="", int CleanupDelayMs=0,
    bool RefuseCleanup=false);
public sealed record ResourceView(string Resource,string State,string[] Users,string[] Waiting,double Value,
    Guid Generation,string LastEvent);
internal sealed record ResourceBinding(string Key,InstrumentPort Port, ResourceRule Rule, bool Extension, string Kind);

internal static class ResourceRules
{
    internal static void Check(TestProgram program,VisualProject project)
    {
        var env=program.Environment;
        var ops=program.Expand().Operations;
        var rules=new HashSet<string>();
        foreach(var r in env.Resources)
        {
            if (r==null || string.IsNullOrWhiteSpace(r.Role) || !rules.Add(r.Role) || !Enum.IsDefined(r.Lifetime) ||
                r.Group==null || r.Group.Length>40 || r.CleanupDelayMs is <0 or >10000 || !double.IsFinite(r.Setpoint))
                throw new InvalidDataException("资源策略无效或重复");
            var device=project.Devices.SingleOrDefault(d=>d.Id==r.Role);
            bool extension=project.DeviceRoles?.Any(x=>x.Id==r.Role)==true;
            Require(device!=null || extension,"不存在设备角色 "+r.Role);
            Require(!extension || r.Lifetime==ResourceLifetime.Run,"扩展设备仅支持整程独占");
            Require(!r.HoldUntilClose || r.Lifetime==ResourceLifetime.Shared,"只有共享状态可保持到卸载");
            if(r.Lifetime==ResourceLifetime.Shared)
                Require(device?.Kind=="电源" && device.Scale==1 && device.Offset==0,"公共设定仅支持未缩放的模拟电源");
            if(r.Lifetime==ResourceLifetime.Operation) Require(device?.Kind=="电压表","仅无状态仪表允许逐次占用");
            foreach(var b in project.Blocks.Where(b=>b.Device==r.Role))
            {
                var op=ops[b.Id];
                if(r.Lifetime==ResourceLifetime.Item) Require(op.Item!=null,"测试项占用的角色不能在项外使用");
                if(r.Lifetime==ResourceLifetime.Shared)
                    Require(b.Kind==BlockKind.Supply && op.Phase is ProgramPhase.Main or ProgramPhase.Setup &&
                        b.Value==r.Setpoint && b.Input=="" && op.Step?.Expression=="","公共状态只能使用一致的固定设定，工位禁止关闭公共输出");
            }
        }
        void ValidateActions(string[] actions,bool init,ItemMethod? item=null)
        {
            Require(actions.Length<=32,"每阶段至多 32 个环境动作");
            foreach(var action in actions)
            {
                if (action is not { Length:>0 and <=128 }) throw new InvalidDataException("环境动作无效");
                var a=action.Split(' ',2);
                Require(a.Length==2 && a[1].Length>0,"动作格式为 log 内容、check 角色或 reset 角色");
                if(a[0]=="log") continue;
                var rule=env.Resources.SingleOrDefault(r=>r.Role==a[1]);
                Require(rule!=null && (a[0]=="check" || !init && a[0]=="reset") &&
                    (item==null ? rule.Lifetime==ResourceLifetime.Shared : rule.Lifetime==ResourceLifetime.Item &&
                        item.Body.Any(x=>x.Node.Device==rule.Role)),"不允许的动作或资源范围 "+action);
            }
        }
        ValidateActions(env.Initialize,true);
        ValidateActions(env.Close,false);
        ValidateActions(env.Fault,false);
        foreach(var item in program.Items) ValidateActions(item.Cleanup,false,item);
        foreach(var op in ops.Values.Where(o=>o.Edge==Boundary.Enter))
        {
            foreach(var action in op.Item!.Cleanup.Where(a=>!a.StartsWith("log ",StringComparison.Ordinal)))
            {
                var role=action.Split(' ',2)[1];
                var mapped=op.Call!.Roles?.GetValueOrDefault(role,role)??role;
                Require(env.Resources.Any(r=>r.Role==mapped && r.Lifetime==ResourceLifetime.Item),
                    "局部清理不能映射到其他占用范围 "+mapped);
            }
        }
    }

    internal static ResourceBinding[] For(VisualProject project,StationPlan plan,string station)
    {
        var rules=project.Program!.Environment.Resources.ToDictionary(r=>r.Role);
        var disabled=project.DisabledSteps();
        return project.Blocks.Where(b=>!disabled.Contains(b.Id) && StationPlan.Role(b)!=null)
            .DistinctBy(StationPlan.Role).Select(b=>{
                var role=StationPlan.Role(b)!;
                var port=plan.Port(station,role);
                if(port==null) return null;
                var rule=rules.GetValueOrDefault(role)??new(role,b.Kind is BlockKind.Read or BlockKind.Retest or BlockKind.Capture
                    ? ResourceLifetime.Operation:ResourceLifetime.Run);
                return new ResourceBinding(port.LeaseKey,port,rule,b.Kind==BlockKind.Device,
                    b.Kind==BlockKind.Device ? role : SimDriver.Role(b.Kind));
            }).OfType<ResourceBinding>().ToArray();
    }

    internal static void Bind(TestProgram program,VisualProject project,StationPlan plan)
    {
        var known=new Dictionary<string,ResourceBinding>(StringComparer.OrdinalIgnoreCase);
        foreach(var station in plan.Ids)
        {
            var bindings=For(project,plan,station);
            foreach(var b in bindings)
            {
                var r=b.Rule;
                if(known.TryGetValue(b.Port.Resource,out var first))
                    Require(first.Kind==b.Kind && first.Rule with {Role=r.Role}==r &&
                        first.Port.Access==b.Port.Access && first.Port.Capacity==b.Port.Capacity,
                        b.Port.Resource+" 资源角色、容量或共享策略冲突");
                known[b.Port.Resource]=b;
                if(r.Lifetime==ResourceLifetime.Shared)
                    Require((!plan.Independent || r.IsolatedWiring) && b.Port.Access==InstrumentAccess.Exclusive &&
                        b.Port.Capacity<=1,"公共输出独立启动需要已确认的隔离路径，且不能混用通道模式");
            }
        }
    }
}
