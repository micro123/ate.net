using System.Text.Json;
using Ate.Visual;
using Ate.Components;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private void FlowPage(TestProgram program,Panel tools,Panel list,Panel props)
    {
        var flow=program.Flow;
        void Apply(ProductFlow next,string id="")=>SaveProgram(program with {Flow=next},id);
        ProgramHeading(list,flow.Title,"选择一个阶段编排步骤。点击调用设置本次参数，打开定义可修改所有引用。");
        string[] phases=["测试准备","主测试","异常处理","工位清理"];
        var stage=StudioUi.Columns("*,*,*,*",phases.Select((title,i)=>
            ProgramButton(title+"  "+new[]{flow.Setup.Length,flow.Main.Length,flow.Fault.Length,flow.Cleanup.Length}[i],
                ()=>{_programView=title;_programKey="";Refresh();},_programView==title)).ToArray());
        list.Add(stage);
        var setup=_programView=="测试准备";
        var fault=_programView=="异常处理";
        var cleanup=fault||_programView=="工位清理";
        var steps=cleanup?(fault?flow.Fault:flow.Cleanup).Select(b=>new ProgramStep(b)).ToArray():setup?flow.Setup:flow.Main;
        void Save(ProgramStep[] next,string id)
        {
            var edit=cleanup ? fault?flow with {Fault=[..next.Select(s=>s.Node)]}:flow with {Cleanup=[..next.Select(s=>s.Node)]} :
                setup?flow with {Setup=next}:flow with {Main=next};
            Apply(edit,id);
        }
        if(cleanup)
            list.Add(Hint(fault?"执行异常时进入，超限和操作员取消单独处理。仅允许受限动作。":
                "正常、取消、异常退出共用。未取得资源时跳过。公共设备由环境收尾。"));
        else
        {
            tools.Add(Section("调用测试项"));
            foreach(var method in program.Items)
                tools.Add(ProgramButton("＋ "+method.Title,()=>{
                    var id=FreeKey("call",Project.Blocks.Select(b=>b.Id));
                    var required=method.Inputs.Where(d=>d.Initial=="").ToArray();
                    if(required.Length==0)
                        Save([..steps,ProgramStep.Call(id,method.Title,method.Id) with {Revision=method.Version}],id);
                    else
                    {
                        var target=NewInspector();
                        target.Add(Section(method.Title+" · 必填实参"));
                        var input=required.ToDictionary(d=>d.Id,d=>Field(target,d.Id+" "+d.Unit,""));
                        target.Add(ProgramButton("插入调用",()=>Save([..steps,ProgramStep.Call(id,method.Title,method.Id,
                            input.ToDictionary(x=>x.Key,x=>x.Value.Text)) with {Revision=method.Version}],id)));
                    }
                }));
            tools.Add(ProgramButton("管理测试项库",()=>ProgramGo("测试项库")));
        }
        if(!cleanup && program.Items.Length>0)
        {
            tools.Add(ProgramButton("按参数表调用",()=>{
                var panel=NewInspector();
                var choose=Options(panel,"测试项",program.Items.Select(m=>m.Id).ToArray(),program.Items[0].Id);
                var group=Field(panel,"分组名称","扫描工况");
                var rows=Multi(panel,"每行一组参数 · JSON 对象，值填写表达式","{}",140);
                panel.Add(Hint("例如 {\"current\":\"0.5\"}。空对象使用默认值。"),
                    ProgramButton("生成调用",()=>{
                        var method=program.Items[choose.SelectedIndex];
                        var id=FreeKey("series",Project.Blocks.Select(b=>b.Id));
                        var calls=method.Series(id,group.Text,Lines(rows).Select(line=>
                            JsonSerializer.Deserialize<Dictionary<string,string>>(line,ProgramJson)??throw new InvalidDataException("参数行无效")));
                        Save([..steps,..calls],id);
                    }));
            }));
        }
        if(!cleanup)
        {
            foreach(var group in steps.Where(s=>s.Method=="" && s.Node.Kind==BlockKind.Group &&
                s.Node.Parent=="" && !s.Node.Disabled))
                tools.Add(ProgramButton("再次调用分组 · "+group.Node.Title,()=>{
                    var id=FreeKey("repeatGroup",Project.Blocks.Select(b=>b.Id));
                    Save([..steps,new(new(id,BlockKind.Call,group.Node.Title,Input:group.Node.Id))],id);
                }));
        }
        ProgramSteps(program,steps,tools,list,props,Save,cleanup);
        var title=Field(tools,"流程名称",flow.Title);
        tools.Add(ProgramButton("应用名称",()=>Apply(flow with {Title=title.Text})),
            ProgramButton("复制为新入口",()=>SaveProgram(program.DuplicateEntry(title.Text),"")));
        tools.Add(ProgramButton("导出当前入口模板",()=>{
            var panel=NewInspector();
            panel.Add(Section("领域工程模板"),Hint("导出当前流程、工程内方法、环境、模拟设备和规格。请先检查默认值。"));
            var library=Field(panel,"模板标识","domain."+Project.Name);
            var version=Field(panel,"版本","1");
            panel.Add(ProgramButton("保存模板库",()=>SaveLibrary(ProgramBlueprint.Export(Project,library.Text,int.Parse(version.Text)))));
        }));
        if(program.OtherFlows!=null)
        {
            tools.Add(Section("切换入口 · 只执行当前流程"));
            foreach(var entry in program.OtherFlows)
                tools.Add(ProgramButton(entry.Title,()=>SaveProgram(program.SelectEntry(entry.Title),"")));
            tools.Add(ProgramButton("移除当前入口",()=>SaveProgram(program with {
                Flow=program.OtherFlows[0],OtherFlows=program.OtherFlows.Length==1?null:program.OtherFlows[1..]},"")));
        }
    }

    private void MethodPage(TestProgram program,Panel tools,Panel list,Panel props)
    {
        var methods=program.Items;
        var item=methods.FirstOrDefault(i=>i.Id==_itemId)??methods.FirstOrDefault();
        tools.Add(Section("工程内测试项"));
        foreach(var m in methods)
            tools.Add(ProgramButton(m.Title+"   v"+m.Version,()=>ProgramGo("测试项库",m.Id),m==item));
        void Create(ItemMethod? source)
        {
            string id=FreeKey("Method",methods.Select(i=>i.Id));
            var method=source==null ? new ItemMethod(id,"新测试项 "+id,[],[],[],[],[],[],[]) :
                source with {Id=id,Title="副本 "+source.Title,Library=null};
            _itemId=id;
            _methodView="接口";
            SaveProgram(program with {Items=[..methods,method]},"");
        }
        tools.Add(ProgramButton("＋ 新建测试项",()=>Create(null)));
        tools.Add(ProgramButton("引用方法或工具库",()=>Guard(LoadLibraries)),ProgramButton("管理工程引用",()=>ShowLibrary("")));
        if(item==null) { list.Add(Hint("在工具箱新建测试项，或在普通工程的序列属性中提取一段步骤。"));return; }
        _itemId=item.Id;
        void Save(ItemMethod next,string? key=null)
        {
            if(item.Library!=null) throw new InvalidDataException("已锁定的测试项只能复制后修改");
            SaveProgram(program with {Items=[..methods.Select(i=>i==item?next:i)]},key);
        }
        var calls=program.Flow.Setup.Concat(program.Flow.Main).Where(s=>s.Method==item.Id).ToArray();
        ProgramHeading(list,item.Title,$"{item.Id}   /   v{item.Version}    ·    修改定义将影响 {calls.Length} 个调用位置");
        string[] views=["接口","测试步骤","局部清理","引用与试跑"];
        list.Add(StudioUi.Columns("*,*,*,*",views.Select(v=>ProgramButton(v,()=>{_methodView=v;_programKey="";Refresh();},v==_methodView)).ToArray()));
        tools.Add(ProgramButton("复制测试项",()=>Create(item)),ProgramButton("删除测试项",()=>{
            if(calls.Length>0) throw new InvalidOperationException("请先移除所有调用");
            SaveProgram(program with {Items=[..methods.Where(m=>m!=item)]},"");
        }));
        if(item.Library!=null)
            tools.Add(Hint("锁定来源 "+item.Library+" · 复制后可独立编辑"));
        else
        {
            var library=Field(tools,"方法库标识","methods."+item.Id);
            var version=Field(tools,"库版本",item.Version.ToString());
            tools.Add(ProgramButton("导出方法库",()=>SaveLibrary(Project.ExportMethod(item.Id,library.Text,int.Parse(version.Text)))));
        }
        if(_methodView=="接口")
        {
            var title=Field(list,"测试项名称",item.Title);
            var reads=Field(list,"外部读取 · 以逗号分隔",string.Join(", ",item.Reads));
            var writes=Field(list,"外部写入 · 以逗号分隔",string.Join(", ",item.Writes));
            string[] Keys(TextBox b)=>b.Text.Split([',','，'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            list.Add(ProgramButton("应用定义",()=>Save(item with {Title=title.Text,Reads=Keys(reads),Writes=Keys(writes)})));
            ValueList(list,props,"输入","I.",item.Inputs,v=>Save(item with {Inputs=v}));
            ValueList(list,props,"输出","O.",item.Outputs,v=>Save(item with {Outputs=v}));
            ValueList(list,props,"局部变量与常量","L.",item.Locals,v=>Save(item with {Locals=v}));
            list.Add(Hint("N.read 表示本次方法体中编号为 read 的测量结果。输出在局部清理完成后提交。"));
        }
        else if(_methodView=="局部清理")
        {
            var actions=Multi(list,"每行一个动作 · log 内容、reset 角色、check 角色",string.Join("\n",item.Cleanup),150);
            list.Add(ProgramButton("应用局部清理",()=>Save(item with { Cleanup=Lines(actions) })));
        }
        else if(_methodView=="引用与试跑")
        {
            list.Add(Section("调用位置"));
            foreach(var s in calls) list.Add(ProgramButton(s.Node.Id+"    "+s.Node.Title,()=>ProgramGo("测试流程",key:s.Node.Id)));
            list.Add(Section("单项试跑 · 工位 "+Station),Hint("只运行当前定义和环境保护，不执行原流程准备或其他测试项。试跑使用独立仿真会话。"));
            var arguments=item.Inputs.Where(d=>d.Access!=ValueAccess.Constant).ToDictionary(d=>d.Id,d=>Field(list,d.Id+" "+d.Unit,d.Initial));
            list.Add(StudioUi.Command("试跑测试项",()=>Guard(()=>{
                var call=ProgramStep.Call("trial",item.Title,item.Id,arguments.ToDictionary(p=>p.Key,p=>p.Value.Text)) with {Revision=item.Version};
                var trial=(program with {OtherFlows=null,Flow=new("单项试跑",[],[call],[],[])}).Apply(Project with {Display=null,Template=null});
                TryItem(trial);
            }),true));
        }
        else
        {
            if (item.Library==null)
            {
                tools.Add(ProgramButton("设备占用块…",()=>
                {
                    var panel=NewInspector();
                    panel.Add(Section("连续设备占用"),Hint("启用分段后，每行填写一个占用块。系统按块整组申请，块尾关断和回读，块间可交给其他工位。"),
                        Hint("范围要覆盖全部短时仪器，不能嵌套。清空范围可恢复按原策略申请。"));
                    var ranges=Multi(panel,"块编号 首步编号 末步编号",item.DeviceRanges(),108);
                    panel.Add(ProgramButton("应用占用范围",()=>Save(item.ArrangeDevices(ranges.Text),"")),
                        Section("步骤编号 · 不含块标题"));
                    foreach(var step in item.Body.Where(p=>!p.DeviceScope))
                        panel.Add(Hint(step.Node.Id+"    "+step.Node.Title+"    "+step.Node.Device));
                }));
            }
            ProgramSteps(program,item.Body,tools,list,props,(v,key)=>Save(item with {Body=v},key),false);
        }
    }
    private void TryItem(VisualProject trial)
    {
        if(_stop!=null) throw new InvalidOperationException("请先结束当前仿真");
        var station=Station;
        var token=(_stop=new()).Token;
        Transport();
        var wiring=Stations;
        Status="单项试跑中…";
        Pending=Task.Run(async ()=>{
            string message;
            try
            {
                var result=await VisualRun.Execute(_storage,trial,[new(station,"TRIAL-"+station)],token,
                    stationsPlan:StationPlan.For(trial,wiring));
                var run=result.Results.Single();
                message=$"单项试跑    {run.State}    {run.Verdict}    "+string.Join(" ",run.Errors);
                foreach(var step in run.Steps)
                    if(step.Outputs.GetValueOrDefault("program")?.Text is {} text)
                        _dispatcher.TryPost(()=>Log.Write("单项试跑",text,station));
            }
            catch(Exception e) { message=e.Message; }
            _dispatcher.TryPost(()=>{_stop?.Dispose();_stop=null;Transport();Status=message;Log.Write("单项试跑",message,station);});
        });
    }

    private void ProgramSteps(TestProgram program,ProgramStep[] steps,Panel tools,Panel list,Panel props,
        Action<ProgramStep[],string> save,bool cleanup)
    {
        string NewId()=>FreeKey("s",Project.Blocks.Select(b=>b.Id).Concat(steps.Select(s=>s.Node.Id)));
        void Append(Block node)=>save([..steps,new(node)],node.Id);
        tools.Add(Section(cleanup?"受限动作":"设备与工具"));
        foreach(var role in Project.DeviceRoles??[])
            foreach(var op in role.Driver.Domain.Available(role.Link).Where(a=>!cleanup||a.SafeCleanup))
                tools.Add(ProgramButton(role.Id+" · "+op.Title,()=>Append(op.Block(NewId(),role.Id))));
        if(!cleanup)
            foreach(var library in Project.Libraries??[])
                foreach(var tool in library.Content.Nodes.Where(t=>t.Public && !t.Checklist))
                    tools.Add(ProgramButton(library.Content.Title+" · "+tool.Title,()=>{
                        var panel=NewInspector();
                        panel.Add(Section(tool.Title+" · "+library.Pin));
                        var args=tool.Inputs.ToDictionary(i=>i.Key,i=>Field(panel,i.Title+" · "+i.Type.Identity+" "+i.Type.Unit,
                            i.Default==null?"":JsonSerializer.Serialize(i.Default,ProgramJson)));
                        panel.Add(Hint("填写上游步骤编号或 编号.输出。固定值使用 JSON，记录表使用 @表名。"),
                            ProgramButton("插入工具",()=>{
                                Connection Bind(Inlet port)
                                {
                                    var text=args[port.Key].Text.Trim();
                                    if(text.StartsWith('@')) return new(port.Key,Table:text[1..]);
                                    if(text.StartsWith('{')) return new(port.Key,Value:JsonSerializer.Deserialize<SimpleSharp.TestEngine.TestValue>(text,ProgramJson));
                                    var parts=text.Split('.',2);
                                    return new(port.Key,parts[0],parts.Length==2?parts[1]:"");
                                }
                                Append(ComponentAuthor.Instance(Project,library.Pin.Id,tool.Key,NewId(),bindings:
                                    [..tool.Inputs.Where(i=>args[i.Key].Text.Trim()!="").Select(Bind)]));
                            }));
                    }));
        BlockKind[] kinds=cleanup?[BlockKind.Note,BlockKind.Read,BlockKind.Load,BlockKind.Supply]:
            [BlockKind.Supply,BlockKind.Load,BlockKind.Read,BlockKind.Wait,BlockKind.Constant,BlockKind.Note,
             BlockKind.Report,BlockKind.Check,BlockKind.Repeat,BlockKind.Sweep,BlockKind.Group,BlockKind.IfFail,
             BlockKind.IfPass,BlockKind.IfInside,BlockKind.IfOutside,BlockKind.Break,BlockKind.Continue,BlockKind.Add,
             BlockKind.Subtract,BlockKind.Multiply,BlockKind.Divide,BlockKind.Absolute,BlockKind.Gain,BlockKind.Capture,BlockKind.Mean,
             BlockKind.Span,BlockKind.Rms,BlockKind.CrossingFrequency,BlockKind.DutyCycle];
        foreach(var kind in kinds)
            tools.Add(ProgramButton(kind==BlockKind.Note&&!cleanup?"记录或赋值":Label(kind),()=>{
                var b=NewBlock(kind) with {Id=NewId()};
                if(cleanup) b=b with {Value=0};
                Append(b);
            }));
        list.Add(StudioUi.Columns("*,*,*",Section("步骤 / 调用"),Section("来源 / 动作"),Section("参数 / 写入")));
        foreach(var step in steps)
        {
            var b=step.Node;
            var label=(b.Disabled?"[停用] ":"")+(b.Parent==""?"":"↳ ")+(step.DeviceScope?"占用 · "+b.Id:b.Title);
            string detail=step.Method=="" ? step.Target!=""?step.Target:step.Expression!=""?step.Expression:Summary(b) :
                string.Join("  ",step.Arguments?.Select(x=>x.Key+"="+x.Value)??[]);
            var select=ProgramButton(label,()=>{_programKey=b.Id;Refresh();},_programKey==b.Id);
            select.ToolTipText=b.Id+"   "+label;
            var source=step.Method==""?Hint(b.Device!=""?b.Device+" · "+Label(b.Kind):Label(b.Kind)):
                (Control)ProgramButton(step.Method+"  ↗",()=>ProgramGo("测试项库",step.Method));
            list.Add(StudioUi.Columns("*,*,*",select,source,Hint(detail==""?"默认参数":detail)));
        }
        if(steps.Length==0) {list.Add(Hint("从工具箱添加步骤。"));return;}
        int index=Math.Max(0,Array.FindIndex(steps,s=>s.Node.Id==_programKey));
        var selected=steps[index];
        var node=selected.Node;
        void Apply(ProgramStep update)=>save([..steps.Select((s,i)=>i==index?update:s)],update.Node.Id);
        props.Add(Section("步骤属性 · "+node.Id));
        if(selected.DeviceScope)
        {
            props.Add(Hint("设备占用块在首步前申请设备，末步后自动交还。通过工具箱的「设备占用块…」调整范围或移除分组。"));
            return;
        }
        var title=Field(props,"名称",node.Title);
        var parent=cleanup?null:Field(props,"上级容器编号",node.Parent);
        var disabled=cleanup?null:Toggle(props,"停用本步",node.Disabled);
        Block Header()=>node with {Title=title.Text,Parent=parent?.Text??"",Disabled=disabled?.IsChecked??false};
        if(selected.Method!="")
        {
            var method=program.Items.Single(i=>i.Id==selected.Method);
            props.Add(ProgramButton("打开定义 · "+method.Title,()=>ProgramGo("测试项库",method.Id)),Section("实参 · 留空用默认值"));
            var args=method.Inputs.Where(d=>d.Access!=ValueAccess.Constant).ToDictionary(x=>x.Id,x=>Field(props,x.Id+" "+x.Unit+"   默认 "+x.Initial,selected.Arguments?.GetValueOrDefault(x.Id)??""));
            props.Add(Section("输出写回 · 可留空"));
            var results=method.Outputs.ToDictionary(x=>x.Id,x=>Field(props,"R."+node.Id+"."+x.Id,selected.Results?.GetValueOrDefault(x.Id)??""));
            var roles=method.Body.Select(s=>s.Node.Device).Where(r=>r!="").Distinct().ToDictionary(r=>r,r=>Field(props,"设备 "+r,selected.Roles?.GetValueOrDefault(r)??""));
            var vars=method.Reads.Concat(method.Writes).Distinct().ToDictionary(v=>v,v=>Field(props,"环境 "+v,selected.Variables?.GetValueOrDefault(v)??""));
            var spec=Field(props,"判定规格覆盖",selected.Specification);
            var stop=Toggle(props,"超限后结束主测试",selected.StopOnFail);
            Dictionary<string,string> Entries(Dictionary<string,TextBox> map)=>map.Where(p=>p.Value.Text!="").ToDictionary(p=>p.Key,p=>p.Value.Text);
            props.Add(ProgramButton("应用调用",()=>Apply(selected with {Node=Header(),Arguments=Entries(args),
                Results=Entries(results),Variables=Entries(vars),Roles=Entries(roles),StopOnFail=stop.IsChecked,Specification=spec.Text})));
        }
        else if (node.Kind == BlockKind.Device &&
            Project.DeviceRoles?.SingleOrDefault(r => r.Id == node.Device)?.Driver.Domain.Resolve(node.Action).Form is { } form)
        {
            props.Add(Section(node.Device + " · 设备参数"));
            var edit = Ate.Views.DeviceParameterEditor.Add(props, form, node.Settings!);
            props.Add(ProgramButton("应用步骤", () => Apply(selected with { Node = Header() with { Settings = edit() } })));
        }
        else
        {
            var id=Field(props,"步骤编号",node.Id);
            var input=cleanup?null:Field(props,"上游步骤编号",node.Input);
            var second=ScalarMath.Binary(node.Kind)?Field(props,"输入 B",node.InputB??""):null;
            var val=Field(props,"数值",N(node.Value));
            var unit=Field(props,"单位",node.Unit);
            var role=SimDriver.Role(node.Kind)!=""?Field(props,"仪器角色",node.Device):null;
            var expression=cleanup?null:Field(props,"表达式 · I / L / G / S / N / R",selected.Expression);
            var points=node.Kind==BlockKind.Sweep?Field(props,"扫描值",node.Values):null;
            var target=node.Kind==BlockKind.Note&&!cleanup?Field(props,"赋值目标",selected.Target):null;
            var mode=target==null?null:Options(props,"写入方式",Enum.GetNames<ValueUpdate>(),selected.Update.ToString());
            var expected=mode==null?null:Field(props,"条件更新 · 期望值",selected.Expected);
            var min=node.Judge||node.Condition?Field(props,"下限",N(node.Low)):null;
            var max=min==null?null:Field(props,"上限",N(node.High));
            var spec=node.Judge?Field(props,"规格名称",node.Spec):null;
            props.Add(ProgramButton("应用步骤",()=>Apply(selected with {Node=Header() with {Id=id.Text,Value=Number(val),Unit=unit.Text,
                Input=input?.Text??"",InputB=second?.Text is {Length:>0} other?other:null,Device=role?.Text??node.Device,
                Values=points?.Text??node.Values,Low=min==null?node.Low:Number(min),High=max==null?node.High:Number(max),Spec=spec?.Text??node.Spec},
                Expression=expression?.Text??"",Target=target?.Text??"",Update=(ValueUpdate)(mode?.SelectedIndex??0),Expected=expected?.Text??""})));
        }
        void Move(int dir)
        {
            var copy=steps.ToArray();
            (copy[index],copy[index+dir])=(copy[index+dir],copy[index]);
            save(copy,node.Id);
        }
        if(index>0) props.Add(ProgramButton("上移",()=>Move(-1)));
        if(index<steps.Length-1) props.Add(ProgramButton("下移",()=>Move(1)));
        props.Add(ProgramButton("复制步骤",()=>{
            var copy=selected with {Node=node with {Id=NewId()}};
            save([..steps.Take(index+1),copy,..steps.Skip(index+1)],copy.Node.Id);
        }),ProgramButton("删除步骤",()=>save([..steps.Where((_,i)=>i!=index)],"")));
        var text=Multi(list,"高级 · 当前步骤完整参数",JsonSerializer.Serialize(selected,ProgramJson),120);
        list.Add(ProgramButton("校验并应用完整参数",()=>Apply(JsonSerializer.Deserialize<ProgramStep>(text.Text,ProgramJson)??throw new InvalidDataException("缺少步骤"))));
    }
}
