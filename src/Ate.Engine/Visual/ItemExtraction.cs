namespace Ate.Visual;

public sealed record ItemExtraction(VisualProject Project,ItemMethod Method,ProgramStep Call)
{
    public static ItemExtraction Create(VisualProject project,IEnumerable<string> selected,string id,string title)
    {
        var program=TestProgram.Import(project);
        var ids=selected.ToHashSet();
        var steps=program.Flow.Main;
        var take=steps.Where(s=>ids.Contains(s.Node.Id)).ToArray();
        if(take.Length==0 || take.Length!=ids.Count || take.Any(s=>s.Method!="" || s.Expression!="" ||
            s.Node.Kind is BlockKind.Call or BlockKind.Parallel or BlockKind.Component or BlockKind.Inspection or BlockKind.Panel))
            throw new InvalidDataException("请在主测试选择一段普通步骤或设备动作");
        var index=Array.IndexOf(steps,take[0]);
        var parent=take[0].Node.Parent;
        if(!take.SequenceEqual(steps.Skip(index).Take(ids.Count)) || take.Any(s=>s.Node.Parent!=parent && !ids.Contains(s.Node.Parent)) ||
            steps.Any(s=>ids.Contains(s.Node.Parent)&&!ids.Contains(s.Node.Id)))
            throw new InvalidDataException("需要连续的完整子树");
        var before=steps.Take(index).Select(s=>s.Node).ToDictionary(b=>b.Id);
        var after=steps.Skip(index+take.Length).ToArray();
        var inputs=new List<ProgramValue>();
        var outputs=new List<ProgramValue>();
        var arguments=new Dictionary<string,string>();
        var body=new List<ProgramStep>();
        var used=project.Blocks.Select(b=>b.Id).ToHashSet();
        string Fresh(string prefix)
        {
            for(int i=1;;i++) if(used.Add(prefix+i)) return prefix+i;
        }
        var callId=Fresh("invoke");
        var aliases=new Dictionary<string,string>();
        foreach(var s in take)
        {
            var b=s.Node;
            string Map(string source)
            {
                if(source=="" || ids.Contains(source)) return source;
                if(aliases.TryGetValue(source,out var alias)) return alias;
                var src=before[source];
                if(src.Wave || src.Judge && b.Kind is BlockKind.IfFail or BlockKind.IfPass)
                    throw new InvalidDataException("请选择完整的波形或判定分支");
                var input=Fresh("arg");
                inputs.Add(new(input,Unit:src.Unit));
                arguments.Add(input,"N."+source);
                body.Insert(0,new(new(input,BlockKind.Constant,src.Title,Unit:src.Unit),"I."+input));
                return aliases[source]=input;
            }
            body.Add(new(b with { Parent=b.Parent==parent?"":b.Parent,Input=Map(b.Input),
                InputB=b.InputB==null?null:Map(b.InputB) }));
        }
        var exports=new List<ProgramStep>();
        foreach(var s in take)
        {
            var b=s.Node;
            if(!after.Any(a=>a.Node.Input==b.Id || a.Node.InputB==b.Id || a.Expression.Contains("N."+b.Id) ||
                a.Node.Component?.Inputs.Any(i=>i.Source==b.Id)==true)) continue;
            if(b.Wave || !b.HasOutput || b.Parent!=parent || after.Any(a=>a.Node.Input==b.Id && a.Node.Kind is BlockKind.IfFail or BlockKind.IfPass))
                throw new InvalidDataException("请把依赖分支或波形的步骤一起提取");
            outputs.Add(new(b.Id,Unit:b.Unit,Initial:"N."+b.Id));
            exports.Add(new(new(b.Id,BlockKind.Constant,b.Title,parent,Unit:b.Unit),"R."+callId+"."+b.Id));
        }
        var method=new ItemMethod(id,title,[..body],[..inputs],[..outputs],[],[],[],[]);
        var call=new ProgramStep(new(callId,BlockKind.Group,title,parent),Method:id,Arguments:arguments);
        var result=program with {Items=[..program.Items,method],
            Flow=program.Flow with {Main=[..steps.Take(index),call,..exports,..after]}};
        return new(result.Apply(project),method,call);
    }
}
