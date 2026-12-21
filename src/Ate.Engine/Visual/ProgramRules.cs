using Ate.Scripts;

namespace Ate.Visual;

internal static class ProgramRules
{
    static readonly ProgramValue Number = new("value");
    static readonly ProgramValue Text = new("value","text");
    internal static void Require(bool condition,string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    internal static Dictionary<string,ProgramValue> Symbols(TestEnvironment env)
    {
        Dictionary<string,ProgramValue> result = new()
        {
            ["S.id"]=Text with { Access=ValueAccess.ReadOnly }, ["S.serial"]=Text with { Access=ValueAccess.ReadOnly },
            ["S.index"]=Number with { Access=ValueAccess.ReadOnly }
        };
        Declare(result,"G.",env.Globals);
        Declare(result,"S.",env.Station);
        return result;
    }

    private static void Declare(Dictionary<string,ProgramValue> symbols,string prefix,ProgramValue[] declarations)
    {
        if (declarations is not { Length: <=64 }) throw new InvalidDataException("每组至多 64 个变量");
        foreach (var d in declarations)
        {
            if (d == null || !Formula.Identifier(d.Id) || !symbols.TryAdd(prefix+d.Id,d) ||
                d.Type is not ("number" or "text" or "boolean" or "array" or "record" or "artifact") || prefix=="G." && d.Type=="artifact" || !Enum.IsDefined(d.Access) ||
                d.Initial == null || d.Unit == null || d.Unit.Length > 32 || d.Min > d.Max ||
                d.Type != "number" && (d.Type!="array" && d.Unit != "" || d.Min != null || d.Max != null) ||
                d.Writable && (prefix != "G." || d.Access != ValueAccess.Variable))
                throw new InvalidDataException(prefix + d?.Id + " 声明重复、类型或属性无效");
        }
    }

    internal static ProgramValue Find(Dictionary<string,ProgramValue> symbols,string key) =>
        symbols.TryGetValue(key,out var d) ? d : throw new InvalidDataException("找不到变量或上游结果 " + key);

    internal static void Check(TestProgram program,VisualProject project,ProgramLayout layout)
    {
        var env=program.Environment;
        var symbols=Symbols(env);
        // Program evidence is stored in one bounded TestValue.Text per step.
        static int Cost(ProgramValue d)=>d.Id.Length+48+(d.Type=="text"?256:32);
        Require(env.Globals.Concat(env.Station).Sum(Cost)<=14000,"环境与工位变量快照过大");
        if (env.Constraints == null || env.Resources == null || env.Initialize == null || env.Close == null || env.Fault == null)
            throw new InvalidDataException("测试环境声明不完整");
        void FormulaCheck(string source, ProgramValue target, Func<string,ProgramValue> lookup)
        {
            if(target.Structured)
            {
                var data=target.Evaluate(source,key=>{
                    var from=lookup(key);
                    Require(from.Type==target.Type && from.Unit==target.Unit && (!from.Sensitive||target.Sensitive),
                        "结构化引用类型、单位或敏感性不一致 "+key);
                    return from;
                });
                if(data is not ProgramValue) target.Check(data);
                return;
            }
            bool constant=true;
            object Lookup(string key)
            {
                constant=false;
                ProgramValue input;
                try { input=lookup(key); }
                catch(InvalidDataException) when(key.Count(c=>c=='.')>=2)
                {
                    var cut=key.LastIndexOf('.');
                    var container=lookup(key[..cut]);
                    var member=key[(cut+1)..];
                    if(container.Type!="record" && !(container.Type=="array" && member.StartsWith("at") &&
                        int.TryParse(member.AsSpan(2),out int i) && i is >=0 and <1024)) throw;
                    input=Number with {Unit=container.Unit,Sensitive=container.Sensitive};
                }
                Require(target.Type!="number" || input.Type!="number" || target.Unit==input.Unit, key+" 单位不匹配");
                Require(!input.Sensitive || target.Sensitive,"敏感变量不能写入普通变量或设备");
                return input.Sample;
            }
            var f=new Formula(source,Lookup,true);
            f.Evaluate(target.Type,true);
            if (constant) target.Check(new Formula(source,Lookup,true).Evaluate(target.Type));
        }
        void Initial(string prefix,ProgramValue[] values,Dictionary<string,ProgramValue> table)
        {
            var ready=new HashSet<string>();
            var path=new HashSet<string>();
            void Visit(ProgramValue d)
            {
                if (ready.Contains(d.Id)) return;
                Require(path.Add(d.Id),"初始化循环引用 "+d.Id);
                if (d.Initial != "")
                    FormulaCheck(d.Initial,d,key=>{
                        var other=Find(table,key);
                        Require(prefix!="G." || key.StartsWith("G."),"全局初始化不能依赖工位");
                        Require(d.Access!=ValueAccess.Constant || other.Access==ValueAccess.Constant,"常量只能引用常量");
                        if (key.StartsWith(prefix,StringComparison.Ordinal) && values.Contains(other)) Visit(other);
                        return other;
                    });
                else Require(d.Access==ValueAccess.Variable,"常量和只读值必须初始化 "+d.Id);
                ready.Add(d.Id);
                path.Remove(d.Id);
            }
            foreach (var d in values) Visit(d);
        }
        Initial("G.",env.Globals,symbols);
        Initial("S.",env.Station,symbols);
        foreach(var rule in env.Constraints)
        {
            if(rule == null || string.IsNullOrWhiteSpace(rule.Title)) throw new InvalidDataException("约束名称无效");
            FormulaCheck(rule.Condition,new("condition","boolean"),key=>Find(symbols,key));
        }
        foreach(var item in program.Items)
        {
            var table=new Dictionary<string,ProgramValue>(symbols);
            Declare(table,"I.",item.Inputs);
            Declare(table,"L.",item.Locals);
            Declare(table,"O.",item.Outputs);
            Require(item.Inputs.Concat(item.Locals).Sum(Cost)<=14000 && item.Outputs.Sum(Cost)<=14000,
                "测试项输入、局部或输出快照过大");
            foreach(var input in item.Inputs)
            {
                Require(input.Access!=ValueAccess.Constant || input.Initial!="","常量输入必须有值 "+input.Id);
                if(input.Initial!="") FormulaCheck(input.Initial,input,k=>throw new InvalidDataException("输入默认值应为字面量"));
            }
            foreach(var key in item.Reads.Concat(item.Writes)) Find(symbols,key);
            foreach(var key in item.Writes) Writable(symbols,key);
            var localTable=new Dictionary<string,ProgramValue>(table);
            foreach(var key in localTable.Keys.Where(k=>k.StartsWith("O.") || ((k.StartsWith("S.") || k.StartsWith("G.")) && !item.Reads.Contains(k))).ToArray())
                localTable.Remove(key);
            Initial("L.",item.Locals,localTable);
            foreach(var part in item.Body)
                if (part?.Node == null || part.Method != "") throw new InvalidDataException("测试项不允许嵌套调用");
            foreach(var output in item.Outputs) Require(output.Initial!="","需要输出表达式 "+output.Id);
        }

        var caller=new Dictionary<string,ProgramValue>(symbols);
        var tableInUse=caller;
        var containers=new Dictionary<string,Block>();
        bool inMain=false;
        foreach(var b in layout.Blocks)
        {
            var op=layout.Operations[b.Id];
            var step=op.Step;
            if (!inMain && op.Phase==ProgramPhase.Main)
            {
                inMain=true;
                // Setup observations are deliberately not visible as main-flow data.
                foreach(var key in caller.Keys.Where(k=>k.StartsWith("N.") || k.StartsWith("R.")).ToArray())
                    caller.Remove(key);
            }
            if (op.Phase is ProgramPhase.Fault or ProgramPhase.Cleanup)
            {
                if(op.Edge==Boundary.None)
                    Require(!b.Disabled && b.Input=="" && (b.Kind is BlockKind.Note or BlockKind.Read ||
                        b.Kind is BlockKind.Load or BlockKind.Supply && b.Value==0 ||
                        b.Kind==BlockKind.Device && project.DeviceRoles!.Single(d=>d.Id==b.Device).Driver.Domain.Resolve(b.Action).SafeCleanup),
                        "退出阶段仅允许无依赖的记录、回读和安全清理");
                continue;
            }
            if (b.Parent!="")
            {
                Require(layout.Operations[b.Parent].Phase==op.Phase,"跨阶段父级无效");
                var parent=layout.Operations[b.Parent];
                Require(parent.Call==op.Call || op.Edge==Boundary.Enter && parent.Call==null &&
                    parent.Step?.Node.Kind==BlockKind.Group,"不能跨越测试项边界");
            }
            if (b.Kind==BlockKind.Call)
                Require(layout.Operations[b.Input].Call==op.Call && layout.Operations[b.Input].Phase==op.Phase &&
                    layout.Operations[b.Input].Edge==Boundary.None,"已有分组调用不能跨阶段或直接重入测试项");
            foreach (string key in new[]{b.Input,b.InputB??""}.Concat(b.Component?.Inputs.Select(c=>c.Source)??[]).Where(x=>x!=""))
                Require(layout.Operations.TryGetValue(key,out var producer) && producer.Phase==op.Phase && producer.Call==op.Call,"请通过工位变量或显式输出跨阶段传值");
            if (b.Container) containers[b.Id]=b;
            if(step==null) continue;
            for (var parent=b.Parent;parent!="";parent=containers[parent].Parent)
                if (containers[parent].Kind==BlockKind.Parallel)
                    Require(op.Call==null && step.Target=="" && step.Expression=="","并行分支不能读写程序变量或调用测试项");
            if (op.Item!=null && b.Kind is BlockKind.Break or BlockKind.Continue)
            {
                string id=b.Parent;
                while(id!="" && !containers[id].Loop && id!=op.Call!.Node.Id) id=containers[id].Parent;
                Require(id!="" && containers[id].Loop,"禁止跳出测试项边界");
            }
            if (op.Edge==Boundary.Enter)
            {
                var item=op.Item!;
                Require(step.Target=="" && step.Expression=="" && step.Arguments?.Keys.All(k=>item.Inputs.Any(v=>v.Id==k))!=false &&
                    step.Results?.Keys.All(k=>item.Outputs.Any(v=>v.Id==k))!=false &&
                    step.Roles?.Keys.All(k=>k!="" && item.Body.Any(v=>v.Node.Device==k))!=false &&
                    step.Variables?.Keys.All(k=>item.Reads.Contains(k)||item.Writes.Contains(k))!=false,"调用映射无效 "+b.Title);
                var aliases=new HashSet<string>();
                tableInUse=new();
                foreach(var key in item.Reads.Concat(item.Writes).Distinct())
                {
                    var expected=Find(symbols,key);
                    var mapped=op.Resolve(key);
                    var actual=Find(symbols,mapped);
                    Require(aliases.Add(mapped) && key[..2]==mapped[..2] && actual.Unit==expected.Unit && actual.Type==expected.Type && actual.Sensitive==expected.Sensitive &&
                        (expected.Access!=ValueAccess.Constant || actual.Access==ValueAccess.Constant),"环境映射冲突 "+key);
                    if(item.Writes.Contains(key)) Writable(symbols,mapped);
                    if(item.Reads.Contains(key)) tableInUse[key]=actual;
                }
                foreach(var input in item.Inputs)
                {
                    Require(input.Access!=ValueAccess.Constant || step.Arguments?.ContainsKey(input.Id)!=true,"常量不可覆盖 "+input.Id);
                    string expr=step.Arguments?.GetValueOrDefault(input.Id,input.Initial)??input.Initial;
                    Require(expr!="",b.Title+" 缺少参数 "+input.Id);
                    FormulaCheck(expr,input,k=>Find(caller,k));
                }
                Declare(tableInUse,"I.",item.Inputs);
                Declare(tableInUse,"L.",item.Locals);
            }
            else if (op.Edge==Boundary.Return)
            {
                var targets=new HashSet<string>();
                int returnBudget=op.Item!.Outputs.Sum(Cost);
                foreach(var d in op.Item!.Outputs)
                {
                    FormulaCheck(d.Initial,d,k=>Find(tableInUse,k));
                    caller.Add("R."+step.Node.Id+"."+d.Id,d);
                    if(step.Results?.TryGetValue(d.Id,out var target)==true)
                    {
                        Require(symbols.ContainsKey(target),"输出只能写回环境变量");
                        var v=Writable(symbols,target);
                        returnBudget+=2*Cost(v);
                        Require(returnBudget<=14000,"写回记录过大，请减少同时写回的输出");
                        Require(targets.Add(target) && v.Type==d.Type && v.Unit==d.Unit && (!d.Sensitive||v.Sensitive),"输出映射冲突 "+d.Id);
                    }
                }
                tableInUse=caller;
            }
            else
            {
                Require(step.Arguments==null && step.Results==null && step.Roles==null && step.Variables==null &&
                    step.Specification=="" && !step.StopOnFail && Enum.IsDefined(step.Update),"普通步骤含调用属性");
                if(step.Target!="")
                {
                    Require(b.Kind==BlockKind.Note && step.Expression!="" && b.Input=="","赋值请使用记录步骤和表达式");
                    Require(!step.Target.StartsWith("L.") || op.Item!=null,"仅方法体能写局部变量");
                    if (op.Item!=null && !step.Target.StartsWith("L.")) Require(op.Item.Writes.Contains(step.Target),"未声明写入 "+step.Target);
                    var dest=step.Target.StartsWith("L.") ? Writable(tableInUse,step.Target) : Writable(symbols,op.Resolve(step.Target));
                    Require(step.Update is ValueUpdate.Set or ValueUpdate.CompareExchange || dest.Type=="number","原子运算需要数值");
                    FormulaCheck(step.Expression,dest,k=>Find(tableInUse,k));
                    if(step.Update==ValueUpdate.CompareExchange) FormulaCheck(step.Expected,dest,k=>Find(tableInUse,k));
                }
                else if(step.Expression!="")
                {
                    Require(b.Input=="" && b.Kind is BlockKind.Constant or BlockKind.Note or BlockKind.Supply or BlockKind.Load or BlockKind.Device or BlockKind.Wait,
                        "表达式只用于独立数值、记录、等待或设备输入");
                    if (b.Kind==BlockKind.Device) Require(project.DeviceRoles!.Single(d=>d.Id==b.Device).Driver.Domain.Resolve(b.Action).Input!=null,"设备动作无输入");
                    FormulaCheck(step.Expression,Number with { Unit=b.Unit },k=>Find(tableInUse,k));
                }
                if(b.Kind==BlockKind.Capture || b.Kind==BlockKind.Device && b.Wave)
                    tableInUse["N."+step.Node.Id]=new("wave","artifact");
                if(b.HasOutput && !b.Wave && step.Target=="")
                    tableInUse["N."+step.Node.Id]=Number with { Unit=b.Unit };
            }
        }
        ResourceRules.Check(program,project);
    }

    static ProgramValue Writable(Dictionary<string,ProgramValue> symbols,string key)
    {
        var d=Find(symbols,key);
        Require((key.StartsWith("L.")||key.StartsWith("S.")||key.StartsWith("G.")&&d.Writable) &&
            d.Access==ValueAccess.Variable,"禁止写入 "+key);
        return d;
    }

    internal static void Bind(TestProgram program,VisualProject project,StationPlan plan)
    {
        if(plan.Ids.Length>1)
            foreach(var op in program.Expand().Operations.Values)
                if(op.Step is { } step)
                    Require(!(step.Update==ValueUpdate.Set && op.Resolve(step.Target).StartsWith("G.")) &&
                        step.Results?.Values.Any(v=>v.StartsWith("G."))!=true,"多工位全局写入需要原子操作");
        ResourceRules.Bind(program,project,plan);
    }
}
