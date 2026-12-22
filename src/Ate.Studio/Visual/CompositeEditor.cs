using Ate.Devices;
using Ate.DeviceSdk;
using Ate.Simulation;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;
using static Ate.StudioUi;

namespace Ate;

public sealed partial class VisualDesk
{
    internal Func<string?>? ChooseComposite;
    internal Func<string,bool,string?>? ExportComposite;
    private CompositeEditor? _compositeEditor;

    private void OpenComposites(string tab)
    {
        Page="组合设备";
        (_compositeEditor??=new(this)).Go(tab);
    }

    private void CompositePage(Panel tools,ScrollViewer board,Panel props) =>
        (_compositeEditor??=new(this)).Render(tools,board,props);

    private sealed partial class CompositeEditor
    {
        private readonly VisualDesk _desk;
        private VisualProject Project=>_desk.Project;
        private readonly Dictionary<string,CompositeDraft> _models;
        private CompositeDraft _draft;
        private string _tab="并用组合";
        private (string Text,Action Accept)? _pending;
        private string? _focus;
        private CompositeDevice Model=>_draft.Model;
        private CompositePort Port=>_draft.Port;

        internal CompositeEditor(VisualDesk desk)
        {
            _desk=desk;
            _models=(Project.Composition?.Models??[]).Concat(SimulationRuntime.CompositeExamples())
                .DistinctBy(m=>m.Model).ToDictionary(m=>m.Model,m=>new CompositeDraft(m));
            _draft=Project.Composition?.Models.FirstOrDefault() is { } model ? _models[model.Model] : _models["m2"];
        }

        private static string Title(string key)=>key switch {
            "dc"=>"直流源","ac"=>"交流源","load"=>"电子负载","monitor"=>"直流监测",_=>key };
        private static string Upper(string id)=>id.ToUpperInvariant();
        private static string Display(string id)=>id is "m1" or "m2"?Upper(id):id;
        private static string Summary(CompositePort p)=>string.Join("  /  ",p.Functions.Select(Title));
        private static TextBlock Cell(string value,Color? ink=null)
        {
            var label=Text(value,14,ink,false);
            label.ToolTipText=value;
            label.ScrollOnOverflow=true;
            return label;
        }

        private static TextBlock Center(string value)
        {
            var t=Cell(value,Muted);
            t.HorizontalAlignment=Alignment.Center;
            return t;
        }

        private Button Act(string label,Action run,bool primary=false,string? name=null)
        {
            var button=Command(label,()=>_desk.Guard(run),primary);
            button.Height=31;
            button.Padding=new(6,2);
            if(name!=null) button.Name=name;
            return button;
        }

        private ComboBox Choice(string id,string label,string[] items,int index,Action<int> select)
        {
            var box=new ComboBox {Name=id,AccessibleName=label,Height=32,Items=items,SelectedIndex=index};
            box.SelectionChanged+=(_,_)=>{
                if (box.SelectedIndex>=0 && box.SelectedIndex!=index)
                    _desk._dispatcher.TryPost(()=>{
                        if (box.Context!=null && box.SelectedIndex>=0) _desk.Guard(()=>select(box.SelectedIndex));
                    });
            };
            return box;
        }

        private CheckBox Tick(string id,string label,bool value,Action<bool> change,bool centered=false)
        {
            var check=new CheckBox {Name=id,AccessibleName=label,ToolTipText=label,Text=centered?"":label,
                Height=30,IsChecked=value,HorizontalAlignment=centered?Alignment.Center:Alignment.Stretch};
            if (centered) check.Width=24;
            // Replacing the controls inside a property notification would feed all the
            // new initial values back into the current GuiNet change batch.
            check.Observe(ToggleButton.IsCheckedProperty,e=>{
                if (e.NewValue==value) return;
                _desk._dispatcher.TryPost(()=>{
                    if (check.Context==null) return;
                    _desk.Guard(()=>{ _focus=id; change(check.IsChecked); });
                });
            });
            if (_focus==id)
            {
                _focus=null;
                _desk._dispatcher.TryPost(()=>check.Context?.TryFocus(check));
            }
            return check;
        }

        internal void Go(string tab,string? port=null)
        {
            _pending=null;
            _tab=tab;
            if (port!=null) _draft.SelectedPort=port;
            _desk.Refresh();
        }

        private void Changed()
        {
            _draft.Modified=true;
            Go(_tab);
        }

        private void Confirm(string description,Action action)
        {
            _pending=(description,action);
            _desk.Refresh();
        }

        private void Select(CompositeDraft draft)
        {
            _draft=draft;
            Go(_tab);
        }

        private void Add(CompositeDevice model,bool modified=true)
        {
            var draft=new CompositeDraft(model){Modified=modified};
            void Accept() { _models[model.Model]=draft; Select(draft); }
            if (_models.ContainsKey(model.Model)) Confirm($"覆盖 {model.Model} 的当前草稿？已应用的工程配置保持不变。",Accept);
            else Accept();
        }

        private void Apply(CompositeSetup? setup)
        {
            if (setup is {Models.Length:0,Bindings.Length:0,Points.Length:0,Requirements.Length:0}) setup=null;
            var next=(Project with {Composition=setup}).WithSchema();
            next.Validate();
            _=StationPlan.ForEditing(next);
            if (_desk.Stations!=null) _=StationPlan.ForEditing(next,_desk.Stations);
            _desk.Edit(next);
        }

        private CompositeSetup WithModel(CompositeDevice model)
        {
            var old=Project.Composition??CompositeSetup.Empty;
            var models=old.Models.ToDictionary(m=>m.Model);
            models[model.Model]=model;
            return old with {Models=[..models.Values]};
        }

        private void ApplyModel()
        {
            var model=_draft.Build();
            Apply(WithModel(model));
            _draft.Modified=false;
            Go(_tab);
            _desk.Status=$"已将 {model.Model} 应用到工程。保存工程后可随运行包发布。";
        }

        private void Export(bool script)
        {
            var model=_draft.Build();
            if (_desk.ExportComposite?.Invoke(model.Model,script) is not { } path) return;
            CompositeDraft.Save(path,model,script);
            _desk.Status="已导出 "+Path.GetFileName(path);
        }

        internal void Render(Panel tools,ScrollViewer board,Panel props)
        {
            var body=new EditorList("组合设备/"+Model.Model+"/"+_tab+"/"+Port.Id) {Padding=new(14,10),Spacing=6};
            body.Show(board);
            var models=_models.Values.ToArray();
            tools.Add(Section("组合型号 · 仿真"),Choice("CompositeModel","组合型号",
                models.Select(d=>Display(d.Model.Model)+(d.Modified?"  *":"")).ToArray(),Array.IndexOf(models,_draft),i=>Select(models[i])));
            void Tool(string title,string page,string icon,string? port=null)
            {
                var b=Row(title,()=>_desk.Guard(()=>Go(page,port)),_tab==page && (port==null || port==Port.Id));
                Decorate(b,icon);
                tools.Add(b);
            }
            Tool("功能与端口","功能与端口","instrument");
            tools.Add(Section("并用与切换"));
            foreach(var p in Model.Ports) Tool(Upper(p.Id)+"  ·  并用组合","并用组合","branch",p.Id);
            Tool("分时交接","分时交接","flow");
            Tool("整机功率","整机功率","supply");
            tools.Add(Section("测试环境"));
            Tool("设备需求","设备需求","limits");
            Tool("角色绑定","角色绑定","bench");
            Tool("JS 模板","JS 模板","scripts");
            if (_pending is { } pending)
            {
                body.Add(Surface(Stack(8,Text(pending.Text,14,Danger),
                    Columns("*,*",Act("取消",()=>Go(_tab)),Act("确认修改",()=>{_pending=null;pending.Accept();},true))),10,Rose));
                board.VerticalOffset=0;
                return;
            }
            if (_tab=="设备需求") { Requirements(body,props); return; }
            if (_tab=="角色绑定") { Bindings(body,props); return; }
            ModelProperties(props);
            switch (_tab)
            {
                case "功能与端口": Functions(body); break;
                case "并用组合": Groups(body); break;
                case "分时交接": Handoff(body); break;
                case "整机功率": Budget(body); return;
                case "JS 模板": Script(body); return;
            }
            body.Add(Rule(),Preview());
        }

        private void ModelProperties(Panel props)
        {
            StudioUi.Section(props,"instrument","型号  /  "+Display(Model.Model));
            var status=Project.Composition?.Models.Any(m=>m.Model==Model.Model)==true ? "已加入工程" : "未加入工程";
            props.Add(Text(_draft.Modified?"草稿有修改，应用后写入工程。":status,14,Muted),
                Act("应用型号到工程",ApplyModel,true,"ApplyCompositeModel"),
                Columns("*,*",Act("导入型号…",()=>{
                    if (_desk.ChooseComposite?.Invoke() is { } path) Add(CompositeDraft.Load(path));
                }),Act("导出型号…",()=>Export(false))));
            var id=Field(props,"新型号标识（小写字母开头）","");
            id.Name="CompositeNewId";
            void Create(bool copy)
            {
                var key=id.Text.Trim();
                if (!DeviceFamily.ValidId(key) || _models.ContainsKey(key))
                    throw new InvalidDataException("请输入未使用的型号标识，仅限小写英文、数字和短横线，最多 32 位。");
                Add(copy?_draft.Build() with {Model=key}:new(key,[new("p1",["dc"],[],[])],false,150));
                Go("功能与端口");
            }
            props.Add(Columns("*,*",Act("新建型号",()=>Create(false)),Act("复制为新型号",()=>Create(true))),
                Rule(),Heading("bench","端口与资源",16),Text(Model.IndependentPorts?"独立端口 · 共用功率预算":"整机共用 · 一次启用一个端口",14,Muted));
            foreach (var p in Model.Ports)
                props.Add(Columns("35,*",Cell(Upper(p.Id),Ink),Text(string.Join("、",p.Functions.Select(f=>
                    f switch { "load"=>"负载","monitor"=>"监测",_=>Title(f) })),13,Body)));
            props.Add(Text("直流总功率    "+_draft.Power+" W",14,Ink),
                Act("设备需求与角色绑定",()=>Go("设备需求")),Act("工位与仪器…",_desk.ConfigureStations));
            if (Project.Composition?.Models.FirstOrDefault(m=>m.Model==Model.Model) is {} stored)
                props.Add(Act("还原工程中的型号",()=>Add(stored,false)),
                    Act("从工程移除型号",()=>{
                        var setup=Project.Composition!;
                        if(setup.Bindings.Any(b=>b.Model==Model.Model)) throw new InvalidDataException("请先解除该型号的角色绑定。");
                        var keep=setup.Models.Where(m=>m.Model!=Model.Model).ToArray();
                        Confirm("从工程移除 "+Model.Model+"？",()=>Apply(setup with {Models=keep}));
                    }));
        }

        private void Script(Panel body)
        {
            ProgramHeading(body,"JavaScript 驱动模板","每个方法对应一个端口和一个接口。宿主按已应用的型号生成仿真驱动并核对命令。");
            try
            {
                var contract=new CompositeContract(_draft.Build());
                body.Add(Columns("*,140",Cell($"{contract.Table.Count} 个方法    ·    共用 SCPI 会话"),Act("导出 JS…",()=>Export(true),true)),
                    new ScrollViewer {Height=380,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                        Content=new ScriptEditor {Text=CompositePolicy.Source(contract),IsReadOnly=true,AccessibleName="组合驱动模板"}});
                body.Add(Text("导出的源码用于开发参考。修改后的脚本不会自动取得组合设备权限。",14,Muted));
            }
            catch(InvalidDataException e) { body.Add(Text(e.Message,14,Danger)); }
        }
    }
}
