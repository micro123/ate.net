using Ate.Components;
using Ate.Controls;
using Ate.Visual;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private void OpenDomainPage(LockedLibrary library)
    {
        var digest=ProjectDigest;
        var fields=new Dictionary<(string Path,string Input),DomainSetting>();
        VisualProject Visit(VisualProject source,Dictionary<(string,string),DomainSetting>? edits)
        {
            Block Bind(string path,Block block)
            {
                if(block.Component is not {} call || call.Package!=library.Pin.Id) return block;
                var definition=source.ResolveComponent(call);
                var connections=call.Inputs.ToList();
                foreach(var input in definition.Inputs.Where(i=>i.Default!=null))
                {
                    var key=(path,input.Key);
                    var binding=connections.SingleOrDefault(c=>c.Key==input.Key);
                    if(edits==null)
                        fields.Add(key,new(path,call.Node,input.Key,binding?.Value??input.Default!));
                    else if(edits.TryGetValue(key,out var change) && change.Value!=null && !fields[key].Value.Equals(change.Value))
                    {
                        input.Check(change.Value);
                        connections.RemoveAll(c=>c.Key==input.Key);
                        connections.Add(new(input.Key,Value:change.Value));
                    }
                }
                return ComponentRules.Resolve(source,block with {Component=call with {Inputs=[..connections]}});
            }

            ProgramStep[] Steps(string prefix,ProgramStep[] steps) =>
                [..steps.Select(s=>s with {Node=Bind(prefix+"/"+s.Node.Id,s.Node)})];
            if(source.Program is not {} p)
                return source with {Blocks=[..source.Blocks.Select(b=>Bind(b.Id,b))]};
            var flow=p.Flow with { Setup=Steps("准备",p.Flow.Setup),Main=Steps("主流程",p.Flow.Main) };
            var items=p.Items.Select(m=>m.Library!=null?m:m with {Body=Steps("测试项/"+m.Id,m.Body)}).ToArray();
            return (p with {Flow=flow,Items=items}).Apply(source);
        }

        _=Visit(Project,null);
        var workspace=Domains.OpenWorkspace(library.Pin,Array.AsReadOnly(fields.Values.ToArray()))
            ?? throw new InvalidOperationException("本库没有可编辑的领域参数，请使用通用编辑器");
        var panel=NewInspector();
        panel.Add(Section(library.Content.Title+" · 领域工作区"),workspace.Content,
            ProgramButton("应用领域参数",()=>{
                if(ProjectDigest!=digest) throw new InvalidDataException("工程已改变，请重新打开领域工作区");
                var changes=new Dictionary<(string,string),DomainSetting>();
                foreach(var entry in workspace.Read())
                {
                    var key=(entry.Path,entry.Input);
                    if(!fields.TryGetValue(key,out var before) || before.Node!=entry.Node || entry.Value==null ||
                        !changes.TryAdd(key,entry)) throw new InvalidDataException("领域参数超出可编辑范围或重复");
                }
                var next=Visit(Project,changes);
                next.Validate();
                ComponentRules.CheckCalls(next);
                next.Display?.Check(next);
                Edit(next);
            }),ProgramButton("取消",Refresh));
    }
}
