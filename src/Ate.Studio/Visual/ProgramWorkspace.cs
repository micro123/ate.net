using System.Globalization;
using System.Text.Json;
using Ate.Visual;
using Ate.Components;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

public sealed partial class VisualDesk
{
    private string _programKey="", _itemId="", _programView="主测试";
    private string _environmentView="设备需求";
    private string _methodView="接口";
    private ItemExtraction? _itemPreview;
    private string _previewDigest="";
    private static readonly JsonSerializerOptions ProgramJson=new(VisualProject.Json)
    {
        WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private void ProgramGo(string page,string item="",string key="")
    {
        Page=page;
        _programKey=key;
        if(item!="") { _itemId=item; _methodView=key==""?"接口":"测试步骤"; }
        if(page=="测试流程" && key!="")
            _programView=Project.Program?.Flow.Setup.Any(s=>s.Node.Id==key)==true?"测试准备":"主测试";
        Refresh();
    }
    private void LoadSignalExample()
    {
        OpenProgramExample(Simulation.SignalExample.Create());
        Stations = new(["A"], StationMode.Batch, 1, []);
        Refresh();
    }
    private void LoadProgramExample()=>OpenProgramExample(ProgramExamples.DcModule());
    private void OpenProgramExample(VisualProject project)
    {
        Replace(project,null);
        _saved="";
        UpdateHeader();
    }
    private void PreviewItem()
    {
        var selected=SelectedForest();
        if(selected.Length==0) throw new InvalidDataException("请选择步骤");
        _itemPreview=ItemExtraction.Create(Project,selected.Select(b=>b.Id),"Method1",selected[0].Title);
        _previewDigest=ProjectDigest;
        ProgramGo("测试项库");
    }
    private static string[] Lines(TextBox box)=>box.Text.Split(['\n','\r'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
    private static TextBox Multi(Panel p,string title,string value,int height=78)
    {
        var box=new TextBox{Text=value,Height=height,AcceptsReturn=true,AccessibleName=title};
        p.Add(Section(title),box);
        return box;
    }
    private Button ProgramButton(string title,Action action,bool active=false)=>Row(title,()=>Guard(action),active);
    private void SaveProgram(TestProgram program,string? key=null)
    {
        var next=program.Apply(Project);
        if(key!=null) _programKey=key;
        _itemPreview=null;
        Edit(next,next.Blocks.FirstOrDefault(b=>b.Id==_programKey)?.Id??next.Blocks[0].Id);
    }
    private static void ProgramHeading(Panel p,string title,string subtitle)
    {
        p.Add(StudioUi.Text(title,20,StudioUi.Ink),Hint(subtitle),StudioUi.Rule());
    }
    private void ProgramPage(Panel tools,ScrollViewer board,Panel props)
    {
        var list=new EditorList(Page+_itemId+_environmentView+_programView+_methodView){Padding=new(16),Spacing=6};
        list.Show(board);
        if (Page == "测试环境")
        {
            EnvironmentTools(tools);
            if (_environmentView == "执行设置")
            {
                ProgramHeading(list, "执行设置", "以下设置保存在当前工程中，应用于所有工位。");
                list.Add(Section("运行时限"), Hint("限制每个工位完成整次测试的总时间。默认 10 分钟，范围 1 至 1440 分钟。"));
                var row = new Panel { Spacing = 4, Width = 232, HorizontalAlignment = Alignment.Start };
                var timeout = Field(row, "工程时限（分钟）", N(Project.TimeoutMinutes ?? 10));
                timeout.Name = "ProjectTimeout";
                row.Add(ProgramButton("应用时限", () =>
                {
                    if (!int.TryParse(timeout.Text, out int minutes) || minutes is < 1 or > 1440)
                        throw new InvalidDataException("请填写 1 至 1440 的整数分钟数。");
                    if (minutes != (Project.TimeoutMinutes ?? 10))
                        Edit(Project with { TimeoutMinutes = minutes == 10 ? null : minutes });
                    Status = $"工程时限为 {minutes} 分钟。";
                }));
                list.Add(row);
                return;
            }
            if (_environmentView == "设备需求")
            {
                RequirementsPage(list, props);
                return;
            }
        }
        if(Project.Program is not {} program)
        {
            if(Page=="测试项库" && _itemPreview!=null && _previewDigest==ProjectDigest)
            {
                var draft=_itemPreview;
                ProgramHeading(list,"提取为测试项 · "+draft.Method.Title,"替换为一次调用。可通过撤销返回原序列。");
                foreach(var step in draft.Method.Body) list.Add(Hint(step.Node.Id+"    "+step.Node.Title+"    "+step.Node.Device));
                list.Add(Section("输入与输出"),Hint(string.Join("　",draft.Method.Inputs.Select(x=>"输入 "+x.Id+" "+x.Unit)
                    .Concat(draft.Method.Outputs.Select(x=>"输出 "+x.Id+" "+x.Unit)).DefaultIfEmpty("无外部绑定"))));
                props.Add(Key("应用提取",()=>Guard(()=>{
                    _itemPreview=null;
                    _itemId=draft.Method.Id;
                    Edit(draft.Project,draft.Call.Node.Id);
                })),ProgramButton("取消提取",()=>{_itemPreview=null;ProgramGo("测试序列");}));
                return;
            }
            ProgramHeading(list,Page,"当前为普通序列工程。启用后保留原步骤，原有末尾收尾移入工位清理。");
            list.Add(StudioUi.Command("启用测试程序",()=>Guard(()=>SaveProgram(TestProgram.Import(Project))),true),
                ProgramButton("打开直流模块 · 环境与参数化测试项示例",LoadProgramExample));
            props.Add(Section("兼容性"),Hint("启用后按 Visual/7 发布，需新版本机 Runner。可撤销或另存工程。"));
            return;
        }
        if(Page=="测试环境") EnvironmentPage(program,tools,list,props);
        else if(Page=="测试流程") FlowPage(program,tools,list,props);
        else MethodPage(program,tools,list,props);
        tools.Add(Section("工程"),ProgramButton("扩展与依赖",()=>{
            var panel=NewInspector();
            panel.Add(Section("当前工程 · 本机静态核对"));
            foreach(var capability in ProgramCapabilities.Inspect(Project))
                panel.Add(Hint((capability.Available?"":"需处理 · ")+capability.Kind+" · "+capability.Identity+"    "+capability.Description));
            panel.Add(ProgramButton("管理工程引用",()=>ShowLibrary("")));
        }),ProgramButton("查看展开序列",()=>{Page="测试序列";Refresh();}));
        if (Page != "测试环境") tools.Add(ProgramButton("工位与仪器…",ConfigureStations));
        Status="修改表单后请点应用。F6 检查工程，F5 仿真当前工位，F11 进入调用。";
    }

    private void EnvironmentTools(Panel tools)
    {
        tools.Add(Section("当前工程"));
        string[] pages = Project.Program == null ? ["设备需求", "执行设置"] :
            ["设备需求", "执行设置", "设备与接线", "变量与常量", "环境生命周期", "运行约束"];
        if (!pages.Contains(_environmentView)) _environmentView = pages[0];
        foreach (string view in pages)
            tools.Add(ProgramButton(view, () => { _environmentView = view; _programKey = ""; Refresh(); }, _environmentView == view));
        tools.Add(Section("设备与工位"), ProgramButton("设备角色", ManageProjectRoles),
            ProgramButton("组合设备与试配", () => OpenComposites("设备需求")),
            ProgramButton("工位与仪器…", ConfigureStations));
        if (Project.Devices.Length != 0 || Project.DeviceRoles == null)
            tools.Add(Section("直流仿真"), ProgramButton("模拟仪器", () => ProgramGo("仪器")),
                ProgramButton("台架接线", () => ProgramGo("台架")));
    }

    private void ManageProjectRoles() => ManageRoles();

    private void RequirementsPage(Panel list, Panel props)
    {
        SetupExecution(list, props);
        props.Add(Section("设备角色"), ProgramButton("定义设备角色", ManageProjectRoles));
        if (Project.Program == null)
            list.Add(Section("测试程序"), ProgramButton("启用测试程序", () => SaveProgram(TestProgram.Import(Project))),
                ProgramButton("打开直流模块 · 环境与参数化测试项示例", LoadProgramExample));
        else list.Add(ProgramButton("打开测试流程", () => ProgramGo("测试流程")));
    }

    private void EnvironmentPage(TestProgram program,Panel tools,Panel list,Panel props)
    {
        var env=program.Environment;
        void Apply(TestEnvironment next)=>SaveProgram(program with {Environment=next});
        if(_environmentView=="变量与常量")
        {
            ProgramHeading(list,"变量与常量","G 由当前环境共享，S 随每件产品重建。表达式使用 G.id、S.id、S.serial 或 S.index。");
            ValueList(list,props,"全局","G.",env.Globals,values=>Apply(env with {Globals=values}));
            ValueList(list,props,"工位","S.",env.Station,values=>Apply(env with {Station=values}));
            list.Add(Hint("内置只读    S.id · 工位编号    S.serial · 序列号    S.index · 工位序号"));
        }
        else if(_environmentView=="环境生命周期")
        {
            ProgramHeading(list,"环境生命周期","每行一个受限动作。log 内容、check 角色，故障和退出还可用 reset 角色。设备动作仅用于声明为共享状态的模拟资源。");
            var init=Multi(list,"首次激活 · 初始化",string.Join("\n",env.Initialize));
            var fault=Multi(list,"公共故障 · 异常处理",string.Join("\n",env.Fault));
            var close=Multi(list,"排空工位后 · 最终清理",string.Join("\n",env.Close));
            list.Add(ProgramButton("应用环境动作",()=>Apply(env with {Initialize=Lines(init),Fault=Lines(fault),Close=Lines(close)})));
            props.Add(Section("退出顺序"),Hint("局部清理 → 工位清理 → 驱动兜底 → 共享资源确认。持有到环境退出的资源在卸载时清理。"));
        }
        else if(_environmentView=="运行约束")
        {
            ProgramHeading(list,"运行约束","布尔表达式在步骤前后检查。条件未知或失效将阻止继续执行。");
            foreach(var c in env.Constraints)
                list.Add(ProgramButton((c.Environment?"整个环境":"当前工位")+"    "+c.Title+"      "+c.Condition,()=>{_programKey=c.Title;Refresh();},_programKey==c.Title));
            list.Add(ProgramButton("＋ 新建约束",()=>{_programKey="";Refresh();}));
            var current=env.Constraints.FirstOrDefault(c=>c.Title==_programKey);
            var title=Field(props,"名称",current?.Title??"");
            var condition=Field(props,"条件",current?.Condition??"true");
            var scope=Options(props,"影响范围",["当前工位","整个环境"],current?.Environment==true?"整个环境":"当前工位");
            var rest=env.Constraints.Where(c=>c!=current).ToArray();
            props.Add(ProgramButton("应用约束",()=>{
                if(rest.Any(c=>c.Title==title.Text)) throw new InvalidDataException("约束名称重复");
                _programKey=title.Text;
                Apply(env with {Constraints=[..rest,new(title.Text,condition.Text,scope.SelectedIndex==1)]});
            }));
            if(current!=null) props.Add(ProgramButton("删除约束",()=>Apply(env with {Constraints=rest})));
        }
        else
        {
            ProgramHeading(list,"设备与接线","点击角色编辑占用范围。物理接线保存在独立的工位配置。");
            var plan=StationPlan.ForEditing(Project,Stations);
            foreach(var r in plan.Roles)
            {
                var bound=plan.Ids.Select(id=>(Id:id,P:plan.Port(id,r.Id))).Where(x=>x.P!=null).ToArray();
                var rule=env.Resources.SingleOrDefault(x=>x.Role==r.Id);
                list.Add(ProgramButton(r.Id+"    "+(rule==null?"按设备默认":LifetimeNames[(int)rule.Lifetime]),()=>{_programKey=r.Id;Refresh();},_programKey==r.Id),
                    Hint(string.Join("    ",bound.Select(x=>$"{x.Id} → {x.P!.Resource} / {x.P.Channel}"))));
                if(bound.GroupBy(x=>x.P!.LeaseKey,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1))
                    list.Add(Hint(rule?.Lifetime==ResourceLifetime.Shared?"共用固定设定，工位退出只释放使用权":"共享同一资源，冲突的工位需排队"));
            }
            var role=plan.Roles.FirstOrDefault(r=>r.Id==_programKey)??plan.Roles.FirstOrDefault();
            if(role==null || role.Id.StartsWith('#')) { props.Add(Hint("先在仪器或设备角色页定义具名角色，然后在流程中绑定。"));return; }
            var selected=env.Resources.SingleOrDefault(x=>x.Role==role.Id)??new(role.Id,ResourceLifetime.Run);
            props.Add(Section("角色 · "+role.Id));
            if (Project.DeviceRoles?.FirstOrDefault(d=>d.Id==role.Id) is { } extension)
            {
                foreach (var link in plan.Ids.Select(id=>plan.Port(id,role.Id)?.Connection??extension.Link).Distinct())
                    props.Add(Hint(ProgramCapabilities.DescribeLeases(extension,link)));
            }
            var segmented=Toggle(props,"分段占用 · 仿真仪表",env.Segmented);
            var lifetime=Options(props,"使用设备",LifetimeNames,LifetimeNames[(int)selected.Lifetime]);
            var group=Field(props,"资源组（可留空）",selected.Group);
            var fixedValue=Field(props,"公共设定值",N(selected.Setpoint));
            var hold=Toggle(props,"保持到环境退出",selected.HoldUntilClose);
            var isolated=Toggle(props,"已确认独立隔离路径",selected.IsolatedWiring);
            var rest=env.Resources.Where(r=>r.Role!=role.Id).ToArray();
            props.Add(ProgramButton("应用资源策略",()=>Apply(env with {Segmented=segmented.IsChecked,Resources=[..rest,selected with {
                Group=group.Text,Lifetime=(ResourceLifetime)lifetime.SelectedIndex,Setpoint=Number(fixedValue),
                HoldUntilClose=hold.IsChecked,IsolatedWiring=isolated.IsChecked}]})),
                ProgramButton("恢复默认策略",()=>Apply(env with {Resources=rest})),
                Hint("默认混合资源整程申请。分段时所有扩展角色都须获准分时，按操作和按项不能混用。"));
            if (Project.DeviceRoles is { Length: > 1 } drivers)
            {
                void SetAll(ResourceLifetime scope)
                {
                    var ids=drivers.Select(d=>d.Id).ToHashSet();
                    var other=env.Resources.Where(r=>!ids.Contains(r.Role));
                    var updated=drivers.Select(d=>(env.Resources.FirstOrDefault(r=>r.Role==d.Id)
                        ?? new ResourceRule(d.Id,scope)) with { Lifetime=scope });
                    Apply(env with { Segmented=scope!=ResourceLifetime.Run,Resources=[..other,..updated] });
                }
                props.Add(Section("全部扩展角色"),
                    ProgramButton("全部按操作分时",()=>SetAll(ResourceLifetime.Operation)),
                    ProgramButton("全部按测试项分时",()=>SetAll(ResourceLifetime.Item)),
                    ProgramButton("全部恢复整程占用",()=>SetAll(ResourceLifetime.Run)));
            }
        }
    }
    private static readonly string[] LifetimeNames=["单次操作","测试项","整次运行","共享固定状态"];
    private static CheckBox Toggle(Panel p,string name,bool value)
    {
        var c=new CheckBox{IsChecked=value,AccessibleName=name};
        p.Add(StudioUi.Columns("24,*",c,Hint(name)));
        return c;
    }
    private void ValueList(Panel list,Panel props,string title,string prefix,ProgramValue[] values,Action<ProgramValue[]> save)
    {
        string LabelOf(ProgramValue v)=>prefix switch
        {
            "I."=>"按值只读","O."=>"返回",
            _=>v.Access switch { ValueAccess.Constant=>"常量",ValueAccess.ReadOnly=>"只读",_=>"可变" }
        };
        list.Add(StudioUi.Columns("*,112",Section(title+"    "+values.Length),ProgramButton("＋ 添加",()=>{_programKey=prefix;Refresh();})));
        foreach(var v in values)
            list.Add(StudioUi.Columns("*,90,*,*",ProgramButton(prefix+v.Id,()=>{_programKey=prefix+v.Id;Refresh();},_programKey==prefix+v.Id),
                Hint(LabelOf(v)),Hint(v.Type+"  "+v.Unit),Hint(v.Sensitive?"••••":v.Initial==""?"未赋值":v.Initial)));
        if(!_programKey.StartsWith(prefix,StringComparison.Ordinal)) return;
        var d=values.FirstOrDefault(x=>prefix+x.Id==_programKey);
        props.Add(Section(title+" · "+(d?.Id??"新建")));
        var name=Field(props,"标识",d?.Id??"");
        string[] types=["number","boolean","text","array","record","artifact"];
        string[] access=["可变","常量","初始化后只读"];
        var type=Options(props,"类型",types,d?.Type??types[0]);
        var unit=Field(props,"单位",d?.Unit??"");
        var init=Field(props,prefix=="O."?"本次输出表达式":"默认值或初始化表达式",d?.Initial??"");
        props.Add(Hint("数组 [1,2] 用 .at0 取值，数值记录用 .字段。产物引用填写 N.采集步骤编号。"));
        var mode=prefix is "I." or "O."?null:Options(props,"可写性",access,access[(int)(d?.Access??ValueAccess.Variable)]);
        var low=Field(props,"下限",d?.Min is double min?N(min):"");
        var high=Field(props,"上限",d?.Max is double max?N(max):"");
        var writable=prefix=="G."?Toggle(props,"允许测试项写入",d?.Writable==true):null;
        var sensitive=Toggle(props,"记录中隐藏值",d?.Sensitive==true);
        var rest=values.Where(x=>x!=d).ToArray();
        props.Add(ProgramButton("应用变量",()=>{
            var value=new ProgramValue(name.Text.Trim(),types[type.SelectedIndex],unit.Text.Trim(),init.Text.Trim(),
                (ValueAccess)(mode?.SelectedIndex??0),low.Text==""?null:Number(low),high.Text==""?null:Number(high),
                writable?.IsChecked==true,sensitive.IsChecked);
            _programKey=prefix+value.Id;
            save(d==null?[..values,value]:[..values.Select(x=>x==d?value:x)]);
        }));
        if(d!=null) props.Add(ProgramButton("删除变量",()=>save(rest)));
    }
}
