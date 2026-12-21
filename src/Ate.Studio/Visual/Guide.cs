using Ate.Collaboration;
using Ate.Controls;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using static Ate.StudioUi;

namespace Ate;

public sealed partial class VisualDesk
{
    private bool BlankProject => _path==null && !RemoteSelected && Project is {Name:"Untitled",Blocks.Length:0}
        && _undo.Count==0 && _redo.Count==0;

    private Control StartSequence(Panel props)
    {
        // Starting the service is always a deliberate click. Merely opening a
        // blank editor or dragging the first step creates no workflow.
        var start=Command("新建并启动 MCP",()=>ShowWorkflows(startMcp:true),true);
        start.Name="StartDocumentWorkflow";
        start.ToolTipText="新建空白工作流，允许本机进程读取和提交草稿。固定端口 7463。";
        var resume=Command("继续工作流",()=>ShowWorkflows());
        resume.Name="ContinueWorkflow";
        resume.ToolTipText="打开最近工作流，也可选择领域模板或手工登记标准。";
        Grid Stage(string icon,string label,bool first=false,bool last=false)
        {
            var mark=Surface(DesktopIcons.Create(icon,21),7,Paper,false);
            mark.VerticalAlignment=Alignment.Center;
            Border LineTo(bool show) => new() {Height=2,VerticalAlignment=Alignment.Center,
                BackgroundColor=show?Edge:Color.Transparent};
            var track=Columns("*,36,*", LineTo(!first),mark,LineTo(!last));
            track.ColumnSpacing=0;
            var caption=StudioUi.Text(label,14,Ink);
            caption.HorizontalAlignment=Alignment.Center;
            var stage=new Grid {RowSpec="36,auto",RowSpacing=6};
            Grid.SetRow(caption,1);
            stage.Add(track,caption);
            return stage;
        }
        var path=Columns("*,*,*,*",Stage("files","标准来源",first:true),Stage("limits","测试要求"),
            Stage("sequence","测试流程"),Stage("publish","工程预览",last:true));
        path.RowSpec="auto";
        path.ColumnSpacing=0;
        var actions=Columns("*,*",start,resume);
        actions.RowSpec="auto";
        var page=Stack(12,StudioUi.Text("从标准文档开始",22,Ink),
            StudioUi.Text("先连接 Agent，再把 PDF 交给它。条款和测试流程由你在 Studio 审核。",14,Muted),
            Surface(path,14,StudioUi.Canvas,false),actions,
            StudioUi.Text($"本机开发模式    {StudioLink.DevelopmentUrl}    无需令牌",13,Muted));
        void Fit(float width)
        {
            page.Spacing=width<575?8:14;
            page.Padding=new(Math.Max(14,(width-660)/2),width<575?10:28);
        }
        Fit(660);
        page.Observe(Control.BoundsProperty,e=>{if(e.NewValue.Width!=e.OldValue.Width) Fit(e.NewValue.Width);});
        void Open(string page) => Guard(()=>{Page=page;Refresh();});
        props.Add(StudioUi.Heading("sequence","手工编排",16),
            StudioUi.Text("从左侧工具箱点击或拖入第一步。选中步骤后，在这里设置输入和判据。",14,Muted),
            Rule(),Command("选择产品模板",()=>Open("产品模板")),
            Command("载入负载扫描",()=>Guard(()=>Replace(VisualExamples.LoadSweep(),null))),
            Command("使用引导  F1",()=>Open("使用引导")));
        return page;
    }

    private void Guide(Panel tools,ScrollViewer board,Panel props)
    {
        void Open(string page) => Guard(() => { Page=page; Refresh(); });
        var panel=Stack(0);
        panel.Padding=new(16,14);
        board.Content=panel;
        var heading=StudioUi.Text("从空白工程到运行包",21,Ink);
        heading.Margin=new(4,0,0,8);
        panel.Add(heading);
        (string Title,string Icon,string Page,string Detail)[] route=[
            ("选择产品","templates","产品模板","从模板或空白工程开始"),
            ("配置仪器","instrument","仪器","添加设备、试读，再到台架接线"),
            ("编排步骤","sequence","测试序列","拖入步骤，设置输入和限值"),
            ("检查与仿真","play","流程图","检查连线，逐步观察结果"),
            ("复用组件","library","工程引用","提取计算，试算并导出组件"),
            ("设计测试页面","designer","视图设计","添加工况表与功率趋势"),
            ("交付与复核","publish","运行历史","发布运行包，复核 Runner 记录")];
        for (int i=0;i<route.Length;i++)
        {
            var (title,icon,page,detail)=route[i];
            var copy=Stack(3,StudioUi.Text(title,16,Ink),StudioUi.Text(detail,13,Muted));
            copy.Margin=new(0,10);
            var target=Tag(page);
            var row=Columns("40,26,*,auto,22",Marker(i+1,i>0,i<route.Length-1),DesktopIcons.Create(icon,20),
                copy,target,new Icon {Source=new SymbolIconSource(Symbol.Forward),IconSize=15,Foreground=Accent,
                    HorizontalAlignment=Alignment.Center,VerticalAlignment=Alignment.Center});
            var button=Link("打开"+page,()=>Open(page),row);
            button.AccessibleName=$"第 {i+1} 步，{title}，{detail}，打开{page}";
            panel.Add(button);
        }
        tools.Add(StudioUi.Heading("guide","快速开始",15),
            Command("标准工作流",()=>ShowWorkflows(),true),
            Command("手工搭建序列",()=>Open("测试序列")),
            Rule(),StudioUi.Text("专项示例",14,Muted),
            Command("界面仪器联调",()=>Open("产品模板")),
            Command("变流器检测",()=>Open("检测方案")));
        props.Add(StudioUi.Heading("into","常用快捷键",16));
        void Shortcut(string label,string key) => props.Add(Columns("*,auto",StudioUi.Text(label),Tag(key,Body,StudioUi.Canvas)));
        Shortcut("改名","F2");
        Shortcut("禁用步骤","Ctrl+D");
        Shortcut("检查","F6");
        Shortcut("仿真或继续","F5");
        Shortcut("暂停","F8");
        Shortcut("切换断点","F9");
        Shortcut("编辑断点条件","Ctrl+F9");
        Shortcut("步入","F11");
        Shortcut("步过","F10");
        Shortcut("步出","Shift+F11");
        Shortcut("停止","Shift+F5");
        Shortcut("搜索日志","Ctrl+F");
        Shortcut("保存","Ctrl+S");
        Shortcut("发布","Ctrl+Shift+B");
        props.Add(Rule(),StudioUi.Text("相关页面",14,Muted));
        foreach (var page in new[]{"台架","操作台","报告"})
            props.Add(Command(page,()=>Open(page)));
        Status = "切换工程时自动保存，退出时确认未保存的修改。Ctrl+Shift+S 可另存为新工程。";
    }
}
