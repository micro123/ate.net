using Ate.Controls;
using Ate.Workflows;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate;

internal sealed partial class WorkflowWorkspace
{
    // Local visual vocabulary shared by the review queue, cards, editors and export view.
    private static readonly Color Ink=Color.FromRgb(0x142F46), Body=Color.FromRgb(0x2F465C),
        Muted=Color.FromRgb(0x52697D), Line=Color.FromRgb(0xD7E1EA), Paper=Color.White,
        Surface=Color.FromRgb(0xF4F7FA), Accent=Color.FromRgb(0x075FAB), Tint=Color.FromRgb(0xE7F2FF),
        Selection=Color.FromRgb(0xF2F8FF),SelectionBorder=Color.FromRgb(0xC9DEF3),
        Positive=Color.FromRgb(0x096451), Mint=Color.FromRgb(0xDDF5EC),
        Caution=Color.FromRgb(0x904905), Sand=Color.FromRgb(0xFFF0D5),
        Negative=Color.FromRgb(0xA02138), Rose=Color.FromRgb(0xFCE6EA);

    private static TextBlock Label(string text,float size=14,Color? color=null,bool wrap=true) =>
        new() {Text=text,FontSize=size,Foreground=color??Ink,Wrap=wrap,VerticalContentAlignment=Alignment.Center};

    private static TextBlock Text(string value,bool accent=false) =>
        Label(value,accent?16:14,accent?Accent:Body);

    private static TextBlock Heading(string value) =>
        new() { Text=value,Wrap=true,FontSize=19,Foreground=Ink,Margin=new(0,5,0,3) };

    private static Grid Columns(string spec,params Control[] controls)
    {
        var grid=new Grid {ColumnSpec=spec,RowSpec="auto",ColumnSpacing=8};
        for (int i=0;i<controls.Length;i++)
        {
            Grid.SetColumn(controls[i],i);
            grid.Add(controls[i]);
        }
        return grid;
    }

    private static Panel Stack(float gap,params Control[] items) => new Panel {Spacing=gap}.Add(items);
    private static Border Divider() => new() {Height=1,BackgroundColor=Line,Margin=new(0,5)};
    private static Border Box(Control content,Color? color=null,int padding=14,bool outline=true) =>
        new() {Child=content,BackgroundColor=color??Paper,Padding=new(padding),BorderThickness=outline?1:0,
            BorderColor=Line,CornerRadius=6};

    // Border paints before its children. Keep square row fills and hover states
    // inside the 5 DIP inner arc, including the first and last rows.
    private static Border RowCard(Panel rows) => Box(rows,Paper,2);

    private static Border Badge(string value,Color ink,Color fill) =>
        new() {Child=Label(value,13,ink),Padding=new(8,3),CornerRadius=4,BackgroundColor=fill,
            HorizontalAlignment=Alignment.Start,VerticalAlignment=Alignment.Center};

    private static Border StatusTag(ReviewStatus state) => state switch
    {
        ReviewStatus.Approved => Badge(State(state),Positive,Mint),
        ReviewStatus.Rejected => Badge(State(state),Negative,Rose),
        ReviewStatus.Outdated => Badge(State(state),Caution,Sand),
        _ => Badge(State(state),Caution,Sand)
    };

    private static Control Mark(Symbol symbol,Color ink,float size=17) => new Icon
    {
        Source=new SymbolIconSource(symbol),Foreground=ink,IconSize=size,VerticalAlignment=Alignment.Center,
        HorizontalAlignment=Alignment.Center,IsHitTestVisible=false
    };

    private static Panel Title(string title,string detail) => Stack(5,Label(title,22),Label(detail,13,Muted));
    private static Grid Fact(string name,string value) => Columns("80,*",Label(name,13,Muted),Label(value,14,Ink));

    private Button Button(string label,Action action,bool active=false,bool editor=false)
    {
        var button=new Button
        {
            Text=label,AccessibleName=label,FontSize=14,Height=36,Padding=new(8,4),
            HorizontalAlignment=Alignment.Stretch,HorizontalContentAlignment=Alignment.Center,
            BorderThickness=1,CornerRadius=5,NormalColor=active?Accent:Paper,
            HoverColor=active?Color.FromRgb(0x075599):Tint,PressedColor=active?Color.FromRgb(0x06477F):Color.FromRgb(0xD1E5FA),
            BorderColor=active?Accent:Color.FromRgb(0xB9CAD9),Foreground=active?Paper:Ink
        };
        button.Click+=(_,_) =>
        {
            if (_closed) return;
            try
            {
                if (Editing && !editor) throw new InvalidOperationException("请先保存这次编辑，或选择取消编辑。");
                action();
            }
            catch (Exception e) { Message(e.Message,true); }
        };
        return button;
    }

    private Button RejectButton(string label,Action action,bool editor=false)
    {
        var b=Button(label,action,editor:editor);
        b.Foreground=Negative;
        b.BorderColor=Color.FromRgb(0xDBB0B9);
        b.HoverColor=Rose;
        return b;
    }

    // An ordinary accessible Button remains the focus and activation target for each row.
    private Button Row(string name,Action click,Control content,bool selected=false,bool flat=false)
    {
        var b=Button(name,click);
        b.Height=null;
        b.HorizontalContentAlignment=Alignment.Stretch;
        b.NormalColor=selected?Tint:Paper;
        b.BorderColor=selected?Accent:Line;
        b.BorderThickness=flat?0:1;
        b.CornerRadius=flat?0:5;
        b.Padding=flat?new(10,9):new(12,11);
        b.Child=content;
        content.IsHitTestVisible=false;
        if (selected) b.AccessibleName=name+"，当前选择";
        return b;
    }

    private Button QueueItem(string id,string title,string detail,ReviewStatus status,bool selected,Action choose)
    {
        var info=Columns("*,auto",Label(id,13,selected?Accent:Muted),StatusTag(status));
        return Row($"{State(status)}    {id}    {title}",choose,
            Stack(5,info,Label(title,16,selected?Accent:Ink),Label(detail,13,Muted)),selected);
    }

    private static Grid Section(string icon,string title) =>
        Columns("22,*",DesktopIcons.Create(icon,20),Heading(title));

    private static Border Meter(int done,int total)
    {
        var fill=new Border {BackgroundColor=Positive,CornerRadius=3};
        var track=new Grid {ColumnSpec=done>0 && done<total ? $"{done}*,{total-done}*" : "*"};
        if (done>0) track.Add(fill);
        return new Border {Height=6,BackgroundColor=Line,CornerRadius=3,Child=track};
    }

    private static Border Summary(string title,int done,int total,string detail) =>
        Box(Stack(9,Label(title,14,Muted),Label($"{done} / {total}",25,Ink),Meter(done,total),Label(detail,13,Muted)));

    private Button? _mcpLink;
    private void RefreshMcpLink()
    {
        if (_mcpLink==null) return;
        bool live=Share is {Closed:false};
        string text=Share is not {Closed:false} session ? "MCP 工具" :
            session.Pending!=null ? "MCP 待审" : session.Approved ? "MCP 已连接" :
            session.Connected ? "MCP 待批准" : session.Http is {Url:null} ? "MCP 启动中" : "MCP 待连接";
        _mcpLink.Text=_mcpLink.ToolTipText=text;
        _mcpLink.AccessibleName=_view==View.Mcp ? text+"，当前页面" : text;
        _mcpLink.Foreground=_view==View.Mcp ? Accent : live ? Color.FromRgb(0x82EAD4) : Paper;
    }

    private Grid Header()
    {
        Button Link(string text,Action open,bool selected=false)
        {
            var b=Button(text,open);
            b.BorderThickness=0;
            b.NormalColor=selected?Paper:Ink;
            b.HoverColor=selected?Tint:Color.FromRgb(0x254D6C);
            b.PressedColor=selected?Tint:Color.FromRgb(0x335B78);
            b.Foreground=selected?Accent:Paper;
            b.Padding=new(3,0);
            b.Height=36;
            if (selected) b.AccessibleName=text+"，当前页面";
            return b;
        }
        var back=Link("返回工程",close);
        back.Child=Columns("16,auto",Mark(Symbol.Back,Paper),Label("工程",14,Paper));
        var start=Link("新建与继续",() => Change(View.Home),_view==View.Home);
        if (Store==null)
            return Columns("84,*",back,Label("测试工作流    /    新建与继续",18,Paper));
        var identity=Stack(2,Label(_shown.Name,15,Paper,false),Label($"{_shown.Template.Title}  ·  r{_shown.Revision}",12,
            Color.FromRgb(0xB7D2E5),false));
        identity.ToolTipText=$"{_shown.Name}  ·  {_shown.Template.Title}  ·  r{_shown.Revision}";
        Button Tab(string label,View target) => Link(label,() => Change(target),_view==target);
        Button Stage(int order,string title,View target,string detail)
        {
            bool current=_view==target;
            string label=$"{order:00}   {title}";
            var tab=Tab(label,target);
            tab.Padding=new(0);
            tab.ToolTipText=title+"    "+detail;
            tab.AccessibleName+="，"+detail;
            var number=Label(order.ToString("00"),12,current?Paper:Ink,false);
            number.HorizontalAlignment=Alignment.Center;
            var dot=new Border {Width=22,Height=22,CornerRadius=11,VerticalAlignment=Alignment.Center,
                BackgroundColor=current?Accent:Color.FromRgb(0xC9DEED),Child=number};
            Border Segment(bool visible) => new() {Height=2,VerticalAlignment=Alignment.Center,
                BackgroundColor=visible?(current?SelectionBorder:Color.FromRgb(0x688AA6)):Color.Transparent};
            var face=Columns("*,22,auto,*",Segment(order>1),dot,Label(title,14,current?Accent:Paper,false),Segment(order<4));
            face.ColumnSpacing=3;
            face.IsHitTestVisible=false;
            tab.HorizontalContentAlignment=Alignment.Stretch;
            tab.Child=face;
            return tab;
        }
        _mcpLink=Tab("MCP 工具",View.Mcp);
        RefreshMcpLink();
        var bar=Columns("74,210,*,*,*,*,100,82,90,58",back,identity,
            Stage(1,"标准来源",View.Sources,$"已登记 {_shown.Sources.Length} 份"),
            Stage(2,"测试要求",View.Requirements,$"已确认 {_shown.Requirements.Count(r=>r.Status==ReviewStatus.Approved)} / {_shown.Requirements.Length}"),
            Stage(3,"测试流程",View.Flows,$"已确认 {_shown.Flows.Count(f=>f.Status==ReviewStatus.Approved)} / {_shown.Flows.Length}"),
            Stage(4,"覆盖与生成",View.Output,"核对覆盖情况及仿真工程预览"),
            _mcpLink,Tab("审核记录",View.History),start,Link("刷新",Show));
        bar.ColumnSpacing=3;
        void Fit(float width)
        {
            identity.Visible=width>=1090;
            bar.ColumnSpec=identity.Visible?"74,194,*,*,*,*,104,82,92,58":"66,0,*,*,*,1.15*,92,72,84,48";
        }
        Fit(host.Bounds.Width);
        bar.Observe(Control.BoundsProperty,e => { if (e.NewValue.Width!=e.OldValue.Width) Fit(e.NewValue.Width); });
        return bar;
    }

    private void Frame()
    {
        if (Store!=null && !Editing) _shown=Store.Current;
        if (_preview!=null && _preview.Revision!=_shown.Revision) _preview=null;
        var root=new Grid {RowSpec="56,auto,*"};
        var bar=new Border {BackgroundColor=Ink,Padding=new(10,9),Child=Header()};
        _notice=Label("",14,Positive);
        _notice.Visible=false;
        _notice.Margin=new(14,6);
        Grid.SetRow(_notice,1);
        var grid=new Grid {ColumnSpacing=1};
        var main=new Border {BackgroundColor=Line,Child=grid};
        Grid.SetRow(main,2);
        root.Add(bar,_notice,main);
        Panel Column(int i,Color background,string name)
        {
            var panel=new Panel {Spacing=10};
            var area=new Border {BackgroundColor=background,Child=new ScrollViewer
            {
                AccessibleName=name,Content=panel,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled
            }};
            Grid.SetColumn(area,i);
            grid.Add(area);
            return panel;
        }
        _nav=Column(0,Surface,"工作流列表");
        _body=Column(1,Paper,"工作流详情");
        _aside=Column(2,Surface,"工作流操作");
        bool editor=Editing;
        void Fit(float width)
        {
            bool dense=width<960, medium=width<1150;
            grid.ColumnSpec=editor ? (dense?"0,*,212":medium?"0,*,248":"0,*,300") :
                dense?"166,*,202":medium?"202,*,242":width>1440?"270,*,304":"248,*,286";
            _nav.Padding=_aside.Padding=new(dense?9:medium?12:16,dense?10:16);
            _body.Padding=new(dense?12:medium?16:24,dense?12:18);
        }
        Fit(host.Bounds.Width);
        root.Observe(Control.BoundsProperty,e => {if (e.NewValue.Width!=e.OldValue.Width) Fit(e.NewValue.Width);});
        host.Child=root;
        desk.Status=Store==null?"创建工作流或继续上次审核。":
            $"工作流  /  {_shown.Name}   ·   r{_shown.Revision}      来源 {_shown.Sources.Length}    要求 {_shown.Requirements.Length}    流程 {_shown.Flows.Length}      仅仿真";
    }
}
