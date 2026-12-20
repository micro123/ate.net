using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Components;

public sealed record Extraction(ComponentLibrary Library, Connection[] Bindings, string[] Selection, string Primary)
{
    public VisualProject Apply(VisualProject project)
    {
        var group = project.Blocks.Where(b => Selection.Contains(b.Id)).ToArray();
        if (group.Length != Selection.Length) throw new InvalidDataException("待提取的节点已改变");
        if (group.Any(b => b.Spec.Length != 0))
            throw new InvalidDataException("组件无法保留型号联动的规格，请在规格编辑器中处理。");
        var last = group[^1];
        var copy = project.Reference(Library);
        var replacement = ComponentAuthor.Instance(copy,Library.Id,Library.Nodes.Single().Key,last.Id,last.Parent,Bindings,Primary)
            with { Title=last.Title,X=last.X,Y=last.Y,DataPosition=last.DataPosition };
        var next = (copy with
        {
            Blocks = project.Blocks.Where(b => !Selection.Contains(b.Id) || b.Id == last.Id)
                .Select(b => b.Id == last.Id ? replacement : b).ToArray()
        }).WithSchema();
        next.Validate();
        ComponentRules.CheckCalls(next);
        next.Display?.Check(next);
        return next;
    }
}

// Extract a contiguous, side-effect-free slice. Only bindings returned separately retain project identifiers.
public static class ComponentAuthor
{
    public static Block Instance(VisualProject project, string package, string key, string id, string parent = "",
        Connection[]? bindings = null, string? primary = null)
    {
        var call = new ComponentCall(package,key,bindings ?? []);
        var node = project.ResolveComponent(call);
        var scalar = node.Outputs.LastOrDefault(o => o.Type is { Kind:OutputKind.Measurement, Limits.Low:not null, Limits.High:not null });
        call = call with { Primary = primary ?? scalar?.Key ?? "" };
        return ComponentRules.Resolve(project,new Block(id,BlockKind.Component,node.Title,parent) { Component=call });
    }

    public static Extraction Extract(VisualProject project, IEnumerable<string> selection, string package, int version,
        string nodeKey, string title, bool withView = true)
    {
        project.Validate();
        var ids = selection.ToHashSet();
        var group = project.Blocks.Where(b => ids.Contains(b.Id)).ToArray();
        if (group.Any(b => b.Spec.Length != 0))
            throw new InvalidDataException("组件无法保留型号联动的规格，请在规格编辑器中处理。");
        var disabled = project.DisabledSteps();
        if (group.Length == 0 || ids.Count != group.Length || group.Any(b => b.Parent != group[0].Parent ||
            disabled.Contains(b.Id) || !ComponentRules.Supported(b.Kind)) ||
            !project.Blocks.SkipWhile(b => b.Id != group[0].Id).Take(group.Length).SequenceEqual(group))
            throw new InvalidDataException("请在同层连续选择已启用的算术、常量、判定或报告步骤");
        if (group.Any(b => b.Spec.Length != 0))
            throw new InvalidDataException("组件无法保留型号联动的规格，请在规格编辑器中处理。");
        var last = group[^1];
        bool Removed(string? id) => id != null && ids.Contains(id) && id != last.Id;
        var dependent = project.Blocks.FirstOrDefault(b => !ids.Contains(b.Id) && (Removed(b.Input) || Removed(b.InputB) ||
            b.Component?.Inputs.Any(i => Removed(i.Source)) == true));
        if (dependent != null) throw new InvalidDataException($"请先重绑下游步骤 {dependent.Title} 引用的内部结果");
        if (project.Display?.Pages.Any(p => p.Views.Any(v => Removed(v.Binding.Source.Instance))) == true)
            throw new InvalidDataException("请先重绑页面引用的内部结果");
        var locals = new Dictionary<string,string>();
        var inputs = new List<Inlet>();
        var links = new List<Connection>();
        var steps = new List<Formula>();
        var outputs = new List<Outlet>();
        var columns = new List<ReportColumn>();
        var scalar = "";
        string Source(string? source)
        {
            if (string.IsNullOrEmpty(source)) throw new InvalidDataException("请先连接待提取步骤的所有输入");
            if (locals.TryGetValue(source,out var expr)) return expr;
            var upstream = project.Blocks.Single(b => b.Id == source);
            if (!upstream.HasOutput || upstream.Wave || disabled.Contains(source))
                throw new InvalidDataException("请输入作用域内的上游数值");
            string key = "input" + (links.Count+1);
            inputs.Add(new(key,"输入 " + (links.Count+1),OutputType.Basic(OutputKind.Number,upstream.Unit)));
            links.Add(new(key,source));
            return locals[source] = key;
        }
        foreach (var original in group)
        {
            var b = project.Resolve(original);
            VisualRun.CheckParameters(b);
            int index = steps.Count+1;
            var args = new List<string>();
            void Parameter(string key,string caption,double value,string unit)
            {
                key += index;
                inputs.Add(new(key,caption + (group.Length == 1 ? "" : $" · {index}"),
                    OutputType.Basic(OutputKind.Number,unit),ComponentRules.Numeric(value,unit)));
                args.Add(key);
            }
            if (b.Kind == BlockKind.Constant) Parameter("constant","常量",b.Value,b.Unit);
            else args.Add(Source(b.Input));
            if (ScalarMath.Binary(b.Kind)) args.Add(Source(b.InputB));
            if (b.Kind == BlockKind.Gain) Parameter("gain","增益",b.Value,"1");
            if (b.Kind == BlockKind.ErrorPercent)
                Parameter("reference","参考值",b.Value,project.Blocks.Single(n => n.Id == b.Input).Unit);
            if (b.Judge) { Parameter("low","下限",b.Low,b.Unit); Parameter("high","上限",b.High,b.Unit); }
            string id = locals[b.Id] = "op" + index;
            steps.Add(new(id,b.Kind,args.ToArray(),b.Unit));
            bool final = b.Id == last.Id;
            if (b.Judge || b.Kind == BlockKind.Report || final)
            {
                var type = b.Judge ? OutputType.Reading(b.Unit,new(b.Low,b.High)) : OutputType.Basic(OutputKind.Number,b.Unit);
                string key = final ? "result" : "result" + index;
                var label = final ? title : (b.Judge ? "判定 " : "记录 ") + index;
                outputs.Add(new(key,label,type,id));
                columns.Add(new(key,label));
                if (b.Judge && final) scalar = key;
            }
        }
        ViewTemplate? view = null;
        var result = outputs[^1];
        if (withView)
        {
            var input = new TemplateInput(result.Key,result.Type);
            var port = input.Port;
            var main = PageView.Create("value",title,port,ViewSelection.For(port),0,0,"reading",4,2) with { Precision=3 };
            view = new(nodeKey,title,1,[input],result.Type.Limits == null ? [main] :
                [main,PageView.Create("range","判定范围",port,ViewSelection.For(port),4,0,"gauge",8,2) with { Precision=3 }]);
        }
        var node = new ComponentDefinition(nodeKey,title,inputs.ToArray(),outputs.ToArray(),steps.ToArray())
            { View=view, Report=columns.ToArray() };
        var library = new ComponentLibrary(package,version,title,[node]);
        library.Validate();
        return new(library,links.ToArray(),group.Select(b => b.Id).ToArray(),scalar);
    }
}
