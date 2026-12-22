using Ate.Devices;
using Ate.DeviceSdk;
using Ate.Extensions;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.Gui.Controls;
using static Ate.StudioUi;

namespace Ate;

public sealed partial class VisualDesk
{
    private sealed partial class CompositeEditor
    {
        private string? _role;
        private string? _instrument;
        private bool _suitableOnly;
        private readonly HashSet<string> _marked = [];
        private DevicePlacement _placement;
        private bool _simultaneous=true;
        private int _newFunction;
        private CompositeSetup Setup => Project.Composition??CompositeSetup.Empty;
        private DeviceRole[] Roles => Project.DeviceRoles??[];

        private void SelectRole(string id,string page)
        {
            _role=id;
            _instrument=null;
            Go(page);
        }

        private static string? Function(DeviceRole role)
        {
            try { return DeviceHost.Current.CompositeFunction(role.Driver); }
            catch (InvalidDataException) { return null; }
        }

        private static DeviceWorkPoint DefaultPoint(string role,string key)=>key switch
        {
            "load"=>new(role,12,3),"ac"=>new(role,220,5),"monitor"=>new(role,0,0),_=>new(role,24,5)
        };

        private static string PointLabel(DeviceWorkPoint? p)=>p==null?"待设置":p.Current==0?"只读":$"{p.Voltage:G} V / {p.Current:G} A";
        private static string Endpoint(CompositeBinding? b)=>b==null?"独立设备":$"{b.Instrument} · {Display(b.Model)} / {Upper(b.Port)}";

        private void Requirements(Panel body,Panel props)
        {
            var roles=Roles;
            var selected=roles.FirstOrDefault(r=>r.Id==_role)??roles.FirstOrDefault();
            var setup=Setup;
            _marked.IntersectWith(roles.Select(r=>r.Id));
            body.Add(Columns("*,108",Heading("limits","设备需求"),Act("角色绑定",()=>Go("角色绑定"))),
                Text("先定义测试所需的角色和工作点。选中多个角色，可以约束它们是否同时使用、能否共用一台仪器。",14,Muted));
            if (roles.Length==0)
            {
                body.Add(Surface(Stack(6,Text("工程还没有设备角色",16,Ink),
                    Text("在右侧添加直流源、交流源、电子负载或监测角色。已有的标准设备角色也会列在这里。",14,Muted),
                    Act("打开设备角色目录",()=>_desk.ManageRoles(browse:true))),12,Soft));
            }
            else
            {
                const string layout="28,*,*,1.2*,1.5*";
                var table=Stack(1,LineOf(Columns(layout,Cell("选"),Cell("角色"),Cell("所需功能"),Cell("工作点"),Cell("默认绑定"))));
                foreach(var r in roles)
                {
                    var f=Function(r);
                    string key=r.Id;
                    var choose=Tick("Require."+key,"选择 "+key,_marked.Contains(key),on=>{
                        if(on) _marked.Add(key);else _marked.Remove(key);
                        Go(_tab);
                    },true);
                    var edit=Row(key,()=>_desk.Guard(()=>SelectRole(key,_tab)),r==selected);
                    edit.ToolTipText="编辑角色 "+key;
                    table.Add(LineOf(Columns(layout,choose,edit,Cell(f==null?r.Driver.Domain.Title:Title(f)),
                        Cell(f==null?"按接口":PointLabel(setup.Point(key))),Cell(Endpoint(setup.Find(key)),Muted)),Array.IndexOf(roles,r)));
                }
                body.Add(table,Rule(),Heading("branch","使用关系",16));
                var sim=Tick("RequireSameTime","同时使用",_simultaneous,on=>{_simultaneous=on;Go(_tab);});
                var placement=Choice("RequirePlacement","物理设备关系",["不限同机或异机","必须同机","必须异机"],(int)_placement,
                    i=>{_placement=(DevicePlacement)i;Go(_tab);});
                var add=Act("添加关系",()=>{
                    var ids=roles.Select(r=>r.Id).Where(_marked.Contains).ToArray();
                    if (setup.Requirements.Any(g=>g.Simultaneous==_simultaneous && g.Placement==_placement && _marked.SetEquals(g.Roles)))
                        throw new InvalidDataException("这组使用关系已经存在。");
                    var next=setup with {Requirements=[..setup.Requirements,new(ids,_simultaneous,_placement)]};
                    Apply(next);
                    _marked.Clear();
                    Go(_tab);
                },true);
                add.IsEnabled=_marked.Count>1 && (_simultaneous || _placement!=DevicePlacement.Any);
                body.Add(Columns("118,*,100",sim,placement,add));
                if (_marked.Count<2) body.Add(Text("请选择至少两个角色。同机需求可以先保存，运行前须完成绑定。",13,Muted));
                if (!_simultaneous) body.Add(Text("分时还需在测试流程划分设备占用段。整程持有的设备仍按同时使用检查。",13,Muted));
                foreach (var requirement in setup.Requirements)
                {
                    var label=requirement.Placement switch {DevicePlacement.Same=>"同机",DevicePlacement.Separate=>"异机",_=>"不限"};
                    body.Add(Columns("*,132,68",Text(string.Join("、",requirement.Roles)),
                        Cell((requirement.Simultaneous?"同时":"按流程")+" · "+label,Muted),
                        Act("移除",()=>Apply(setup with {Requirements=[..setup.Requirements.Where(r=>r!=requirement)]}))));
                    if (setup.Pending(requirement))
                        body.Add(Text("待绑定    "+string.Join("、",requirement.Roles.Where(id=>setup.Find(id)==null)),13,Danger));
                }
            }
            if (selected!=null)
            {
                StudioUi.Section(props,"instrument","工作点 · "+selected.Id);
                if (Function(selected) is {} key)
                {
                    var point=setup.Point(selected.Id)??DefaultPoint(selected.Id,key);
                    if (key!="monitor")
                    {
                        var v=Field(props,"电压上限 / V",N(point.Voltage));
                        var i=Field(props,"电流上限 / A",N(point.Current));
                        v.Name="RequiredVoltage";i.Name="RequiredCurrent";
                        props.Add(Act("保存工作点",()=>Apply(Point(setup,new(selected.Id,Number(v),Number(i))))),
                            Text(key=="dc"?"按电压与电流上限预留功率，不下发限流命令。":"上限用于筛选和检查设备设定。",13,Muted));
                    }
                    else props.Add(Text("直流监测只读，不占用直流功率。"));
                    if (setup.Find(selected.Id)==null && setup.Point(selected.Id)!=null)
                        props.Add(Act("清除工作点约束",()=>Apply(setup with
                            {Points=[..setup.Points.Where(p=>p.Role!=selected.Id)]})));
                    props.Add(Act("为 "+selected.Id+" 选择设备",()=>SelectRole(selected.Id,"角色绑定"),true));
                }
                else props.Add(Text("保留独立设备。组合仿真使用内置 JS 接口。",14,Muted));
                props.Add(Act("编辑角色与连接",()=>_desk.ManageRoles(selected.Id)),Rule());
            }
            StudioUi.Section(props,"instrument","新增设备需求");
            var keys=SimulationRuntime.Functions;
            var domain=SimulationRuntime.Function(keys[_newFunction]);
            var function=Choice("RequiredFunction","所需功能",keys.Select(Title).ToArray(),_newFunction,
                i=>{_newFunction=i;Go(_tab);});
            props.Add(function);
            var name=Field(props,"角色标识",DeviceAuthor.Suggest(Project,domain));
            name.Name="RequiredRole";
            props.Add(Act("添加到工程",()=>{
                string id=name.Text.Trim();
                var role=ModuleExample.Role(domain,id,"uart");
                DeviceExtensionStore.Local.Read().Authorize(role.Driver,DeviceAudience.Studio,Project.Program?.Environment.Segmented==true);
                var next=Project with {DeviceRoles=[..roles,role],Composition=Point(setup,DefaultPoint(id,keys[_newFunction]))};
                if (next.Program is {Environment.Segmented:true} program)
                {
                    var env=program.Environment;
                    next=(program with {Environment=env with {Resources=[..env.Resources,new(id,ResourceLifetime.Item)]}}).Apply(next);
                }
                _role=id;
                _instrument=null;
                _desk.Edit(next);
            },selected==null));
            props.Add(Text("新增角色使用内置 JS 仿真驱动和虚拟串口。需要更多接口时可从设备目录添加。",13,Muted));
        }

        private static CompositeSetup Point(CompositeSetup setup,DeviceWorkPoint point) =>
            setup with {Points=[..setup.Points.Where(p=>p.Role!=point.Role),point]};

        private void Bindings(Panel body,Panel props)
        {
            var roles=Roles;
            var setup=Setup;
            body.Add(Columns("*,108",Heading("bench","角色绑定"),Act("编辑需求",()=>Go("设备需求"))));
            if (roles.Length==0)
            {
                body.Add(Text("请先在设备需求中添加角色，或在并用组合下方试配并新建仿真工程。",14,Muted),
                    Act("添加设备需求",()=>Go("设备需求"),true));
                return;
            }
            var role=roles.FirstOrDefault(r=>r.Id==_role)??roles[0];
            var bound=setup.Find(role.Id);
            var peers=setup.Requirements.Where(r=>r.Placement==DevicePlacement.Same && r.Roles.Contains(role.Id))
                .SelectMany(r=>r.Roles).Select(setup.Find).FirstOrDefault(b=>b!=null);
            string instrument=_instrument??bound?.Instrument??peers?.Instrument??"bench";
            var key=Function(role);
            var point=setup.Point(role.Id)??(key==null?null:DefaultPoint(role.Id,key));
            body.Add(Choice("BindingRole","所需角色",roles.Select(r=>r.Id+"   ·   "+r.Driver.Domain.Title).ToArray(),
                Array.IndexOf(roles,role),i=>SelectRole(roles[i].Id,_tab)),
                Text("当前    "+Endpoint(bound)+"       "+(key==null?"":PointLabel(point)),14,Muted),Rule());
            StudioUi.Section(props,"instrument","物理设备");
            var name=Field(props,"默认资源名（同名共用一台仪器）",instrument);
            name.Name="BindingResource";
            props.Add(Act("刷新候选",()=>{_instrument=name.Text.Trim();Go(_tab);},true),
                Text("资源名按工位自动加后缀。需要跨工位共用时，请在工位配置中指定相同名称。",13,Muted),
                Act("工位与仪器…",_desk.ConfigureStations),Act("编辑工作点",()=>SelectRole(role.Id,"设备需求")));
            if(bound!=null)
                props.Add(Act("恢复为独立设备",()=>{
                    Apply(setup with {Bindings=[..setup.Bindings.Where(b=>b.Role!=role.Id)]});
                }));
            props.Add(Rule(),Heading("limits","工程绑定",16));
            foreach(var r in roles)
                props.Add(Row(r.Id+"   "+Endpoint(setup.Find(r.Id)),()=>_desk.Guard(()=>SelectRole(r.Id,_tab)),r==role));
            if (key==null)
            {
                body.Add(Text("当前角色不支持组合仿真。请使用内置 JavaScript 直流源、交流源、负载或直流电压表。",14,Muted));
                return;
            }
            body.Add(Columns("*,128",Cell("候选设备    /    "+instrument,Ink),
                Tick("SuitableOnly","只看可用",_suitableOnly,on=>{_suitableOnly=on;Go(_tab);})));
            var results=Stack(5);
            int available=0;
            var denied=DeviceAuthor.Errors(DeviceExtensionStore.Local.Read(),role.Driver,Project.Program?.Environment.Segmented==true);
            var candidates=setup.Models.Concat(SimulationRuntime.CompositeExamples()).DistinctBy(m=>m.Model);
            foreach(var model in candidates)
            foreach(var port in model.Ports)
            {
                var binding=new CompositeBinding(role.Id,model.Model,instrument,port.Id);
                var next=Point(WithModel(model),point!) with {Bindings=[..setup.Bindings.Where(b=>b.Role!=role.Id),binding]};
                string? problem=null;
                if (!port.Functions.Contains(key)) problem="未提供"+Title(key);
                else if (denied.Length!=0) problem=denied[0];
                else if (_desk.Stations?.Mappings.Any(m=>m.Role==role.Id && m.CompositePort!=null)==true)
                    problem="该角色的端口由工位配置指定，请在工位与仪器中修改。";
                else
                {
                    try
                    {
                        var draft=(Project with {Composition=next}).WithSchema();
                        next.Validate(draft);
                        _=StationPlan.ForEditing(draft);
                        if (_desk.Stations!=null) _=StationPlan.ForEditing(draft,_desk.Stations);
                    }
                    catch(InvalidDataException e) { problem=e.Message; }
                }
                if (problem!=null && _suitableOnly) continue;
                if (problem==null) available++;
                var apply=Act(bound==binding?"已绑定":"绑定",()=>{
                    if(name.Text.Trim()!=instrument) throw new InvalidDataException("资源名已修改，请先刷新候选。");
                    Apply(next);
                },name:"Bind."+model.Model+"."+port.Id);
                apply.IsEnabled=problem==null && bound!=binding;
                results.Add(Columns("*,68,68",Cell(Display(model.Model)+"   /   "+Upper(port.Id)+"     "+Summary(port),Ink),
                    Tag(problem==null?"可用":"冲突",problem==null?Good:Danger,problem==null?Mint:Rose),apply));
                if (problem!=null) results.Add(Text(problem,13,Danger));
                results.Add(Rule());
            }
            body.Add(results,Text($"共 {available} 个可用端口。候选采用工程已应用的型号和内置示例，草稿须先应用。",13,Muted));
        }
    }
}
