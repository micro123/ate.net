using System.Globalization;
using Ate.Collaboration;
using Ate.Visual;
using Ate.Workflows;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Core;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    internal Func<string?>? ChooseWorkflowTemplate;
    internal Func<bool,string,string?>? ChooseWorkflowExport;
    internal WorkflowWorkspace? Workflows { get; private set; }

    internal void ShowWorkflows(bool startMcp=false)
    {
        var host=Shell.Find<Border>("WorkflowArea");
        if (host.Visible || Shell.Find<Border>("DataWorkspace").Visible || Shell.Find<Border>("Collaboration").Visible) return;
        if (!CanReview || _share is {Closed:false})
        { Status="请先处理当前输入、关闭共享并返回本机空闲工作区。"; return; }
        void EnableEditor(bool enabled)
        {
            Shell.Find<MenuBar>("Menus").IsEnabled=Shell.Find<Toolbar>("MainBar").IsEnabled=
                Shell.Find<DockLayout>("Workspace").IsEnabled=enabled;
            host.Visible=!enabled;
        }
        void Close()
        {
            Workflows?.Dispose();
            Workflows=null;
            host.Child=null;
            EnableEditor(true);
            Status="已返回工程。工作流已保存的内容可在「文件 → 测试工作流」继续。";
        }
        void Open(VisualProject project)
        {
            if (Dirty || !CanReview) throw new InvalidOperationException("请先返回保存当前工程，或选择导出工程集。");
            VisualRun.Check(project);
            Close();
            Replace(project,null);
            _saved="";
            UpdateHeader();
            Checkpoint();
            Status="已打开新的仿真工程，尚未保存。可按 F5 验证。";
        }
        try
        {
            Workflows=new(this,_storage,_dispatcher,host,Close,Open);
            EnableEditor(false);
            if (startMcp) Workflows.NewWithMcp();
            else Workflows.Show();
        }
        catch (Exception e) { Close(); Status=e.Message; }
    }
}

internal sealed partial class WorkflowWorkspace(VisualDesk desk,string storage,IUiDispatcher dispatcher,Border host,
    Action close, Action<VisualProject> open) : IDisposable
{
    private enum View { Home, Sources, Requirements, Flows, Output, Mcp, History }
    private View _view;
    private Panel _nav=null!, _body=null!, _aside=null!;
    private TextBlock _notice=null!;
    private WorkflowBook _shown=null!;
    private WorkflowTemplate _template=WorkflowTemplate.General;
    private string _source="", _requirement="", _flow="";
    private int _index;
    private bool _closed;
    private WorkflowPreview? _preview;
    private ProjectLayout _layout;
    internal WorkflowStore? Store { get; private set; }
    internal StudioShare? Share { get; private set; }
    internal bool Editing
    {
        get;
        private set
        {
            if (field==value) return;
            Share?.SetWorkflowEditing(_shown.Revision,value);
            field=value;
        }
    }

    public void Dispose()
    {
        _closed=true;
        StopShare();
    }

    private static string State(ReviewStatus status) => status switch
    {
        ReviewStatus.Approved => "已确认", ReviewStatus.Rejected => "已拒绝", ReviewStatus.Outdated => "需复核", _ => "待确认"
    };
    private static TextBox Input(Panel panel,string label,string value="",int height=34)
    {
        var box=new TextBox { AccessibleName=label,Text=value,Height=height,AcceptsReturn=height>36 };
        panel.Add(Label(label,13,Muted),box);
        return box;
    }
    private static ComboBox Pick(Panel p,string title,string[] choices,int current=0)
    {
        var pick=new ComboBox {Items=choices,Height=34,SelectedIndex=Math.Max(0,current),AccessibleName=title};
        p.Add(Label(title,13,Muted),pick);
        return pick;
    }
    private void Message(string value,bool error=false)
    {
        _notice.Text=value;
        _notice.Visible=error;
        _notice.Foreground=error?Negative:Positive;
        desk.Status=value;
    }
    private void Change(View view)
    {
        _filter=_index=_projectPage=0;
        _gapsOnly=false;
        _view=view;
        Show();
    }
    internal void NewWithMcp(string name="产品检测方案") =>
        Use(WorkflowStore.Create(storage,name.Trim(),_template),startMcp:true);

    private void Use(WorkflowStore store,bool startMcp=false)
    {
        StopShare();
        Store=store;
        _advancedConnection=false;
        _comments.Clear();
        _preview=null;
        _source=store.Current.Sources.FirstOrDefault()?.Id ?? "";
        _flow=_requirement="";
        _layout=store.Current.Template.Layout;
        if (startMcp) StartDevelopment();
        else Change(View.Sources);
    }
    private void Saved(WorkflowBook book,string message)
    {
        Editing=false;
        _preview=null;
        Show();
        Message($"已保存 · 修订 {book.Revision}    {message}");
    }

    private void ShowSelection()
    {
        float top = ((ScrollViewer)_nav.Parent!).VerticalOffset;
        Show();
        if (top > 0) _nav.Parent!.SetValue(ScrollViewer.VerticalOffsetProperty, top);
    }

    internal void Show()
    {
        if (_closed) return;
        Editing=false;
        Frame();
        switch (_view)
        {
            case View.Home: Home(); break;
            case View.Sources: Sources(); break;
            case View.Requirements: Requirements(); break;
            case View.Flows: Flows(); break;
            case View.Output: Output(); break;
            case View.Mcp: Mcp(); break;
            case View.History: History(); break;
        }
        if (Store != null && _view is not (View.Home or View.Mcp)) Gate();
    }

    private void Gate()
    {
        var gate=WorkflowStore.NextGate(_shown,"generate");
        if (gate == null) return;
        var (first,where,ready)=gate.Before switch
        {
            "extract"=>(View.Sources,"提交条款前",_shown.Sources.Length>0),
            "design"=>(View.Requirements,"设计流程前",_shown.Requirements.Any(r=>r.Status==ReviewStatus.Approved)),
            _=>(View.Flows,"生成工程前",_shown.Flows.Any(f=>f.Status==ReviewStatus.Approved))
        };
        if (!ready || _view<first) return;
        _aside.Add(Divider(),Badge(where+"需复核",Caution,Sand),Heading(gate.Title),Text(gate.Instruction));
        var input=Input(_aside,"复核意见","",70);
        _aside.Add(Button("完成本机复核",() => Saved(Store!.SignGate(_shown.Revision,gate.Id,input.Text),"已复核"),true));
    }

    private void Pager(Panel panel,int total,int size)
    {
        if (total <= size) { _index=0; return; }
        _index=Math.Clamp(_index,0,(total-1)/size);
        var back=Button("上一页",() => { _index--; Show(); });
        var forward=Button("下一页",() => { _index++; Show(); });
        back.IsEnabled=_index>0;
        forward.IsEnabled=(_index+1)*size<total;
        panel.Add(Label($"第 {_index+1} / {(total+size-1)/size} 页",13,Muted),Columns("*,*",back,forward));
    }

    private void Home()
    {
        var files=WorkflowStore.List(storage).ToArray();
        _nav.Add(Section("history","最近工作流"));
        if (files.Length==0) _nav.Add(Label("尚无本机工作流。创建后，已保存的草稿和审核记录会列在这里。",14,Muted));
        Pager(_nav,files.Length,PageSize);
        foreach (var id in files.Skip(_index*PageSize).Take(PageSize))
        {
            var display=WorkflowStore.Label(storage,id);
            int split=display.LastIndexOf("    ·    ",StringComparison.Ordinal);
            _nav.Add(Row(display,() => Use(WorkflowStore.Open(storage,id)),split<0 ? Text(display) :
                Stack(6,Label(display[..split],15),Label(display[(split+9)..],13,Muted)),id==Store?.Current.Id));
        }
        _body.Add(Title("新建测试工作流","从标准来源和条款开始，审核一条或多条流程，再生成仿真工程。"));
        var name=Input(_body,"工作流名称",Store?.Current.Name ?? "产品检测方案");
        _body.Add(Section("templates","选择领域模板"));
        WorkflowTemplate[] templates=[WorkflowTemplate.General,WorkflowTemplate.Power,WorkflowTemplate.Wave];
        if (!templates.Contains(_template)) templates=[..templates,_template];
        foreach (var t in templates)
        {
            var icon=t==WorkflowTemplate.Power?"instrument":t==WorkflowTemplate.Wave?"scope":t==WorkflowTemplate.General?"limits":"templates";
            bool selected=t==_template;
            _body.Add(Row(t.Title,() =>
            {
                string title=name.Text;
                _template=t;
                Show();
                HomeName(title);
            },Columns("28,*,24",Ate.Controls.DesktopIcons.Create(icon,22),Stack(4,Label(t.Title,16,selected?Accent:Ink),
                Label($"{t.Catalog().Length} 种动作   ·   {t.Recipes.Length} 个配方   ·   {t.Gates?.Length??0} 个复核环节",13,Muted)),
                selected?Mark(Symbol.Check,Accent,21):new Border()),selected));
        }
        _body.Add(Columns("*,*",Button("导入自定义模板…",() =>
        {
            if (desk.ChooseWorkflowTemplate?.Invoke() is not { } path) return;
            var t=WorkflowJson.From<WorkflowTemplate>(RunPackage.ReadSnapshot(path,128<<10,default));
            t.Check();
            _template=t;
            string title=name.Text;
            Show();
            HomeName(title);
        }),Button("编辑模板与审核环节",() => TemplateEditor(name.Text))),Divider(),
            Columns("*,*",Button("新建空白工作流",() => Use(WorkflowStore.Create(storage,name.Text.Trim(),_template))),
                Button("新建并启动 MCP",() => NewWithMcp(name.Text),true)),
            Label("本机 MCP 使用固定端口 7463，无需令牌。原件由客户端读取，也可手工登记。",13,Muted));
        _aside.Add(Section("guide","模板说明"),Label(_template.Title,17,Accent),Text($"标识 {_template.Id}   ·   v{_template.Version}"),
            Divider(),Label("提取要求",16),Text(_template.Extract),Label("编排流程",16),Text(_template.Design),Divider(),
            Label("生成规则",16),Text(_template.RequireCoverage?"全部确认要求必须有对应流程。":"可以仅生成已确认的部分。"),
            Label($"4 条预定路径    ·    {_template.Routes?.Length??0} 条领域路径",13,Muted),
            Button("导出模板…",() =>
            {
                if (desk.ChooseWorkflowExport?.Invoke(true,_template.Id) is not { } path) return;
                using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                using var output=new StreamWriter(file);
                output.Write(WorkflowJson.Describe(_template));
                Message("已导出模板");
            }));
    }
    private void HomeName(string name) => _body.Children.OfType<TextBox>().First().Text=name;

    private void TemplateEditor(string name)
    {
        Editing=true;
        Frame();
        _body.Add(Heading("工作流模板"),Text("模板限定领域动作、输入字段、阶段说明、流程配方与复核条件。已创建的工作流保留原模板。"));
        var editor=JsonEditor(_body,"模板 JSON",WorkflowJson.Describe(_template),510);
        _aside.Add(Heading("模板设置"),Text("before 可选 extract、design、generate。多个复核按阶段和列表顺序执行。"),
            Text("requireCoverage 要求处置全部草稿并覆盖已确认要求。layout 可选 Combined、Separate、ByGroup。"),
            Button("校验并用于新工作流",() =>
            {
                var t=WorkflowJson.Parse<WorkflowTemplate>(editor.Text);
                t.Check();
                _template=t;
                Show();
                HomeName(name);
            },true,true),Button("取消编辑",() => { Show(); HomeName(name); },editor:true));
    }

    private static ScriptEditor JsonEditor(Panel panel,string label,string value,int height)
    {
        var editor=new ScriptEditor {AccessibleName=label,Text=value,Json=true};
        panel.Add(new ScrollViewer {Content=editor,Height=height,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto});
        return editor;
    }
}
