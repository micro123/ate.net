using System.Collections.Immutable;
using Ate.Devices;
using Ate.DeviceSdk;
using Ate.Simulation;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;
using static Ate.StudioUi;

namespace Ate;

public sealed partial class VisualDesk
{
    private sealed partial class CompositeEditor
    {
        private static Border LineOf(Control row,int index=-1) => new()
        {
            Child=row, Padding=new(7,2), Height=index<0?32:37,
            BackgroundColor=index<0?Tint:index%2==0?Soft:Paper
        };

        private void Functions(Panel body)
        {
            body.Add(Columns("*,90,108",Heading("instrument","功能与端口"),
                Act("新增端口",()=>{_draft.AddPort(false);Changed();}),
                Act("复制 "+Upper(Port.Id),()=>{_draft.AddPort(true);Changed();})),
                Choice("CompositeSharing","端口关系",["共用资源 · 一次只能启用一个端口","相互独立 · 仍受整机功率限制"],
                    Model.IndependentPorts?1:0,i=>{_draft.Change(Model with {IndependentPorts=i==1});Changed();}));
            const string layout="78,*,*,*,*,60";
            var head=SimulationRuntime.Functions.Select(f=>Center(Title(f)));
            var table=Stack(1,LineOf(Columns(layout,[Cell("端口",Muted),..head,Center("操作")])));
            foreach (var port in Model.Ports)
            {
                var select=Row(Upper(port.Id),()=>{_draft.SelectedPort=port.Id;Go(_tab);},port.Id==Port.Id);
                select.ToolTipText="选择后可复制此端口";
                var uses=Project.Composition?.Bindings.Where(b=>b.Model==Model.Model && b.Port==port.Id).ToArray()??[];
                string Effects(string? key)
                {
                    var affected=port.AllowTogether.Select((row,index)=>(row,index))
                        .Where(x=>key==null || x.row.Contains(key)).Select(x=>(x.index+1).ToString()).ToArray();
                    var paths=port.Transitions.Where(t=>key==null || t.From==key || t.To==key)
                        .Select(t=>Title(t.From)+" → "+Title(t.To)).ToArray();
                    var bindings=uses.Where(b=>key==null || Roles.Any(r=>r.Id==b.Role && Function(r)==key)).Select(b=>b.Role).ToArray();
                    var result=new List<string>();
                    if (affected.Length!=0) result.Add("组合 "+string.Join("、",affected));
                    if (paths.Length!=0) result.Add("交接 "+string.Join("、",paths));
                    if (bindings.Length!=0) result.Add("绑定 "+string.Join("、",bindings));
                    if ((key==null || key=="dc") && port.Functions.Contains("dc")) result.Add("直流功率预算");
                    return result.Count==0?"":"将影响"+string.Join("，",result)+"。";
                }
                var cells=SimulationRuntime.Functions.Select(key=>Tick("Function."+port.Id+"."+key,
                    Upper(port.Id)+" "+Title(key),port.Functions.Contains(key),value=>{
                        void Update() { _draft.SetFunction(port,key,value); Changed(); }
                        if (value) { Update(); return; }
                        Confirm($"取消 {Upper(port.Id)} 的{Title(key)}？{Effects(key)} 工程绑定需另行调整。",Update);
                    },true));
                var remove=Act("删除",()=>Confirm($"删除 {Upper(port.Id)} 及其功能？{Effects(null)} 此操作只修改草稿。",
                    ()=>{_draft.RemovePort(port);Changed();}));
                remove.IsEnabled=Model.Ports.Length>1;
                table.Add(LineOf(Columns(layout,[select,..cells,remove]),Model.Ports.IndexOf(port)));
            }
            body.Add(table,Text("选择端口编号可复制该端口。新增端口默认仅提供一路直流源。",13,Muted));
        }

        private void Groups(Panel body)
        {
            var port=Port;
            bool exclusive=_draft.Exclusive.Contains(port.Id);
            void Mode(bool single)
            {
                if (single) _draft.Exclusive.Add(port.Id);
                else
                {
                    _draft.Exclusive.Remove(port.Id);
                    if (port.AllowTogether.IsEmpty) _draft.Change(port with {AllowTogether=[[]]});
                }
                Changed();
            }
            var groups=Act("指定组合",()=>Mode(false),!exclusive);
            groups.IsEnabled=port.Functions.Length>=2;
            body.Add(Columns("*,90,90",Heading("branch",Upper(port.Id)+"  ·  并用组合"),
                Act("全部互斥",()=>Mode(true),exclusive),groups));
            if (exclusive)
            {
                body.Add(Text(Summary(port),15,Ink),Text("这些功能均可单独使用，同一时刻只允许一个功能。",14,Muted));
                if (!port.AllowTogether.IsEmpty) body.Add(Text("原组合已停用，切回“指定组合”可继续编辑。",13,Muted));
                return;
            }
            body.Add(Text("每行勾选一组可以同时使用的功能。未勾选的功能仍可单独使用。",14,Muted));
            var layout="72,"+string.Concat(port.Functions.Select(_=>"*,"))+"60";
            var table=Stack(1,LineOf(Columns(layout,[Cell("组合",Muted),..port.Functions.Select(f=>Center(Title(f))),Center("操作")])));
            for (int index=0;index<port.AllowTogether.Length;index++)
            {
                int i=index;
                var row=port.AllowTogether[i];
                var cells=port.Functions.Select(key=>Tick($"Group.{port.Id}.{i}.{key}",$"组合 {i+1} {Title(key)}",
                    row.Contains(key),on=>{
                        var next=on?row.Add(key):row.Remove(key);
                        _draft.Change(port with {AllowTogether=port.AllowTogether.SetItem(i,next)});
                        Changed();
                    },true));
                var remove=Act("删除",()=>{
                    var left=port.AllowTogether.RemoveAt(i);
                    _draft.Change(port with {AllowTogether=left});
                    if (left.IsEmpty) _draft.Exclusive.Add(port.Id);
                    Changed();
                },name:"RemoveGroup."+i);
                table.Add(LineOf(Columns(layout,[Cell($"组合 {i+1}"),..cells,remove]),i));
                if (row.Length<2) table.Add(Text($"组合 {i+1} 还需选择 {2-row.Length} 项。",13,Danger));
                else if (port.AllowTogether.Where((r,j)=>j!=i && (r.Length>row.Length || j<i)).Any(other=>row.All(other.Contains)))
                    table.Add(Text($"组合 {i+1} 已被其他行覆盖，应用时会合并。",13,Muted));
            }
            var add=Act("＋ 添加组合",()=>{
                _focus=$"Group.{port.Id}.{port.AllowTogether.Length}.{port.Functions[0]}";
                _draft.Change(port with {AllowTogether=port.AllowTogether.Add([])});
                Changed();
            });
            add.IsEnabled=port.AllowTogether.Length<64;
            body.Add(table,Columns("116,*",add,Text("跨行勾选不会产生新的并用组合。",13,Muted)));
        }

        private void Handoff(Panel body)
        {
            ProgramHeading(body,"分时交接","切换只发生在占用段之间。退出时关闭全部输出、复位设定并回读，失败将隔离整台设备。");
            foreach(var p in Model.Ports)
            {
                if (!(p.Functions.Contains("dc") && p.Functions.Contains("load")))
                {
                    body.Add(Text(Upper(p.Id)+"    需要同时提供直流源和负载功能。",14,Muted));
                    continue;
                }
                CheckBox Direction(string from,string to) => Tick($"Switch.{p.Id}.{from}",Title(from)+" → "+Title(to),
                    p.Transitions.Any(t=>t.From==from && t.To==to),on=>{
                        DeviceTransition transition=new(from,to,"off-verify");
                        _draft.Change(p with {Transitions=on?p.Transitions.Add(transition):p.Transitions.Remove(transition)});
                        Changed();
                    });
                body.Add(Columns("64,*,*",Cell(Upper(p.Id),Ink),Direction("dc","load"),Direction("load","dc")));
            }
            body.Add(Text("仅勾选正向时，下一件若需反向切换，会在发出命令前被拦截。跨端口共用资源时不自动切换。",13,Muted));
        }

        private void Budget(Panel body)
        {
            ProgramHeading(body,"整机功率","按每路直流源的电压、电流上限预留功率。交流供电、负载和监测不抵扣直流预算。");
            var limit=new TextBox {Name="CompositePower",AccessibleName="直流总功率上限",Height=34,Text=_draft.Power};
            var preview=new Border {Child=Preview()};
            limit.Observe(TextBox.TextProperty,_=>{
                _draft.Power=limit.Text;
                _draft.Modified=true;
                _desk._dispatcher.TryPost(()=>{ if (preview.Context!=null) preview.Child=Preview(); });
            });
            body.Add(Columns("122,*,72",Cell("直流总功率上限"),limit,Cell("W",Muted)),
                Text("计入预算    "+string.Join("、",Model.Ports.Where(p=>p.Functions.Contains("dc")).Select(p=>Upper(p.Id)+" 直流源").DefaultIfEmpty("无")),14),
                Rule(),preview);
        }

        private static readonly (string Key,double Voltage,string Title)[] OtherRoles=[
            ("load",12,"负载 · 12 V / 3 A"),("monitor",0,"直流监测"),("ac",220,"交流供电 · 220 V"),
            ("dc",24,"辅助供电 · 120 W"),("dc",16,"辅助供电 · 80 W")];

        private Panel Preview()
        {
            var trial=_draft.Trial;
            var panel=Stack(5,Columns("*,auto",Heading("bench","环境试配",16),Text("主供电   24 V / 5 A",14,Muted)));
            void Set(CompositeTrial next) { _draft.Trial=next;Go(_tab); }
            var ports=Model.Ports.Select(p=>p.Id).ToArray();
            var primary=Choice("TrialPrimary","主供电端口",ports.Select(Upper).ToArray(),Array.IndexOf(ports,trial.PrimaryPort),
                i=>Set(trial with {PrimaryPort=ports[i]}));
            var other=Choice("TrialSecond","第二角色",OtherRoles.Select(r=>r.Title).ToArray(),
                Array.FindIndex(OtherRoles,r=>r.Key==trial.SecondFunction && r.Voltage==trial.SecondVoltage),i=>
                    Set(trial with {SecondFunction=OtherRoles[i].Key,SecondVoltage=OtherRoles[i].Voltage,
                        Timing=OtherRoles[i].Key=="load"?trial.Timing:TrialTiming.Simultaneous}));
            var timing=Choice("TrialTiming","使用关系",["同时使用","供电后带载","带载后供电"],(int)trial.Timing,
                i=>Set(trial with {Timing=(TrialTiming)i}));
            timing.IsEnabled=trial.SecondFunction=="load";
            var separate=Tick("TrialSeparate","必须异机",trial.Placement==DevicePlacement.Separate,
                on=>Set(trial with {Placement=on?DevicePlacement.Separate:DevicePlacement.Same}));
            panel.Add(Columns("*,2*,1.5*",Stack(3,Cell("主供电端口",Muted),primary),Stack(3,Cell("第二角色",Muted),other),
                Stack(3,Cell("使用关系",Muted),timing)));
            double total=120+(trial.SecondFunction=="dc"?trial.SecondVoltage*5:0);
            var info=Cell($"直流预留    {total:G} W   /   {_draft.Power} W",Muted);
            panel.Add(Columns("*,118",info,separate));
            CompositeDevice model;
            try { model=_draft.Build(); }
            catch(InvalidDataException e) { panel.Add(Text(e.Message,14,Danger));return panel; }
            foreach (var p in model.Ports)
            {
                var problem=trial.Conflict(model,p.Id);
                string caption=problem==null ? trial.Timing==TrialTiming.Simultaneous?"可并用":"可分时":"未满足";
                string explanation=problem??(trial.Timing!=TrialTiming.Simultaneous?"释放并核验后切换":
                    p.Id==trial.PrimaryPort?"同一行已授权这两个功能":"独立端口，直流预算满足");
                if (!model.Port(trial.PrimaryPort).Functions.Contains("dc")) explanation="主供电端口缺少直流源。";
                else if (trial.Placement!=DevicePlacement.Separate && !p.Functions.Contains(trial.SecondFunction))
                    explanation=Upper(p.Id)+" 未提供"+Title(trial.SecondFunction)+"。";
                else if (trial.Placement!=DevicePlacement.Separate && p.Id==trial.PrimaryPort && trial.SecondFunction=="dc")
                    explanation="主供电已占用此路直流输出。";
                else if (trial.Placement!=DevicePlacement.Separate && p.Id==trial.PrimaryPort &&
                    trial.Timing==TrialTiming.Simultaneous && !p.Allows(["dc",trial.SecondFunction]))
                    explanation=Upper(p.Id)+" 的直流源与"+Title(trial.SecondFunction)+"互斥。";
                var action=problem==null ? Act("新建仿真",()=>_desk.NewDeviceProject(trial.Example(model,p.Id)),true,"Try."+p.Id)
                    : Act("定位",()=>Locate(trial,p),name:"Locate."+p.Id);
                panel.Add(Columns("40,72,*,90",Cell(Upper(p.Id)),Tag(caption,problem==null?Good:Danger,problem==null?Mint:Rose),
                    Text(explanation,14),action));
            }
            return panel;
        }

        private void Locate(CompositeTrial trial,CompositePort p)
        {
            if (trial.Placement==DevicePlacement.Separate) {Go("设备需求");return;}
            if (!p.Functions.Contains(trial.SecondFunction) || !Model.Port(trial.PrimaryPort).Functions.Contains("dc") ||
                trial.PrimaryPort!=p.Id && !Model.IndependentPorts ||
                trial.PrimaryPort==p.Id && trial.SecondFunction=="dc") Go("功能与端口",p.Id);
            else if (trial.PrimaryPort!=p.Id || _draft.Build().PowerLimitW<120) Go("整机功率");
            else Go(trial.Timing==TrialTiming.Simultaneous?"并用组合":"分时交接",p.Id);
        }
    }
}
