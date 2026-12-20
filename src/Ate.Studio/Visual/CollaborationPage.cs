using Ate.Collaboration;
using Ate.Controls;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using static Ate.StudioUi;

namespace Ate;

// A fixed exit and stop action stay in sight while client settings or a long
// proposal scroll. The left side describes exactly which snapshot is shared.
internal sealed class CollaborationPage
{
    internal readonly Panel Side = Stack(12);
    internal readonly Panel Body = Stack(11);
    private readonly TextBlock _notice = StudioUi.Text("",14,Danger);

    internal CollaborationPage(Border host,string title,Button back,StudioShare? session,Action? stop)
    {
        bool live = session is { Closed:false };
        var actions = Bar(8);
        if (live && stop!=null)
        {
            var end=Command("停止共享",stop);
            end.Foreground=Danger;
            actions.Add(end);
        }
        actions.Add(back);
        var header=Header("remote",title,actions);
        var root=new Grid {RowSpec="auto,*"};
        var layout=new Grid {ColumnSpacing=12};
        var side=Surface(Scroll(Side,"本次共享"),0);
        var page=Surface(Scroll(Body,"协作操作"),0);
        Grid.SetColumn(page,1);
        layout.Add(side,page);
        var canvas=new Border {BackgroundColor=StudioUi.Canvas,Child=layout};
        Grid.SetRow(canvas,1);
        root.Add(header,canvas);
        void Fit(float width)
        {
            bool compact=width<1040;
            layout.ColumnSpec=compact?"218,*":width<1280?"262,*":"296,*";
            layout.ColumnSpacing=compact?8:14;
            canvas.Padding=new(compact?8:16);
            Side.Padding=new(compact?13:18);
            Body.Padding=new(compact?14:22);
        }
        Fit(1280);
        root.Observe(Control.BoundsProperty, e=>{if (e.NewValue.Width!=e.OldValue.Width) Fit(e.NewValue.Width);});
        host.Child=root;
        host.Visible=true;
        string state = !live ? "未共享" : session!.Approved ? "已连接" : session.Connected ? "待批准" :
            session.Http is { Url:null } ? "正在启动" : "等待客户端";
        Side.Add(Columns("*,auto",Heading("station","本机",16),Tag(state,live?Good:Muted,live?Mint:StudioUi.Canvas)),Rule());
        _notice.Visible=false;
        Body.Add(_notice);
        if (!live && session?.Http?.Error is string failure) Error(failure);
    }

    private static ScrollViewer Scroll(Panel content,string label) => new()
    {
        Content=content,AccessibleName=label,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled
    };

    internal void Error(string message)
    {
        _notice.Text=message;
        _notice.Visible=true;
    }

    internal void Context(string icon,string name,string detail,StudioShare? session)
    {
        Side.Add(Heading(icon,name,17),StudioUi.Text(detail,14,StudioUi.Body),Rule(),
            StudioUi.Text(session is {Closed:false,Expiry:{ } until}
                ? $"有效至  {until.ToLocalTime():HH:mm:ss}" : "每次授权有效 15 分钟",14,Accent),
            StudioUi.Text("客户端可能将共享内容发送给外部模型。",13,Muted));
    }

    internal void Title(string icon,string title,string? subtitle=null)
    {
        if (Body.Children.Count>1) Body.Add(Rule());
        Body.Add(Heading(icon,title,18));
        if (subtitle!=null) Body.Add(StudioUi.Text(subtitle,14,Muted));
    }

    internal void Choice(string icon,string label,string detail,Action run)
    {
        var copy = Stack(4,StudioUi.Text(label,15,Ink),StudioUi.Text(detail,13,Muted));
        var face=Columns("30,*,18",DesktopIcons.Create(icon,21),copy,
            new Icon {Source=new SymbolIconSource(Symbol.Forward),IconSize=15,Foreground=Accent,
                HorizontalAlignment=Alignment.Center,VerticalAlignment=Alignment.Center});
        face.RowSpec="auto";
        face.Padding=new(13,10);
        var button=Link(label,run,face);
        button.BorderColor=Line;
        button.BorderThickness=1;
        button.AccessibleName=label+"，"+detail;
        Body.Add(button);
    }

    internal void Connect(StudioShare session,string approval,Action approve,Func<string,Action,Button> button)
    {
        if (session.Approved)
        {
            Body.Add(Surface(Columns("20,*",DesktopIcons.Create("check",18),
                StudioUi.Text("客户端已连接。若工具列表为空，请在客户端刷新。",14,Good)),12,Mint,false));
            return;
        }
        if (session.Connected)
        {
            Title("inspection","核对本机客户端","请在客户端发起连接后，核对本次共享范围。");
            Body.Add(Command(approval,approve,true));
            return;
        }
        Title("remote","本机 HTTP","Studio 启动适配器，客户端使用 Streamable HTTP。");
        Body.Add(McpConnection.Http(session,button));
        if (session.Http == null)
        {
            Title("scripts","stdio","由客户端启动适配器。");
            Body.Add(new TextBox {Text=$"Ate.Studio.Mcp --instance {session.Instance:N} --wait-for-approval",
                IsReadOnly=true,Height=36,AccessibleName="stdio 启动命令"});
        }
    }
}
