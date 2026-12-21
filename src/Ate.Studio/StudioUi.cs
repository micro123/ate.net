using Ate.Controls;
using Ate.Views;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.Gui.Rendering;

namespace Ate;

internal sealed class EditableRows : Panel
{
    internal void Remove(Control row) => RemoveChild(row);
}

// Shared appearance for native Studio controls created outside the .gui layouts.
internal static class StudioUi
{
    internal static readonly Color Ink=Color.FromRgb(0x142F46), Body=Color.FromRgb(0x304A60),
        Muted=Color.FromRgb(0x52697D), Line=Color.FromRgb(0xD8E2EB), Edge=Color.FromRgb(0xB6C8D8),
        Canvas=Color.FromRgb(0xF3F6FA), Soft=Color.FromRgb(0xF7F9FC), Paper=Color.White,
        Good=Color.FromRgb(0x086553), Mint=Color.FromRgb(0xDFF4EC),
        Danger=Color.FromRgb(0xA52D40), Rose=Color.FromRgb(0xFDECEF);
    internal static Color Accent => Application.Current?.Theme.Accent ?? Color.FromRgb(0x075FAB);
    internal static Color Tint => Accent.Equals(Color.FromRgb(0x006859)) ? Mint : Color.FromRgb(0xE7F2FF);

    internal static void BindTitleBar(DslComponent shell)
    {
        shell.Find<Border>("Brand").Child = DesktopIcons.Create("studio", 26);
        var menus = shell.Find<MenuBar>("Menus");
        var indicator = new MenuLock(menus) { Visible = !menus.IsEnabled, AccessibleName = "菜单暂不可用",
            ToolTipText = "返回工作区后可使用菜单" };
        // Reserve the slot in both states so the document title stays put.
        shell.Find<Border>("MenuStatus").Child = indicator;
        menus.Observe(Control.IsEnabledProperty, e => indicator.Visible = !e.NewValue);
    }

    // Keep the window actions outside scrollable content and temporary editors.
    internal static StudioToolWindow ToolWindow(string icon, string caption, Control body, string mode = "仅仿真")
    {
        var shell = new StudioToolWindow();
        shell.Find<Border>("Brand").Child = DesktopIcons.Create("studio", 26);
        shell.Find<Border>("ToolIcon").Child = DesktopIcons.Create(icon, 20);
        shell.Find<TextBlock>("ToolCaption").Text = caption;
        shell.Find<TextBlock>("ToolMode").Text = mode;
        shell.Find<Border>("ToolBody").Child = body;
        return shell;
    }

    private sealed class MenuLock(MenuBar menus) : Control
    {
        protected override void OnRender(RenderContext draw)
        {
            float w = Bounds.Width, h = Bounds.Height;
            if (w < 14 || h < 16) return;
            var background = menus.BackgroundColor ?? Canvas;
            draw.FillRect(new(0, 0, w, h - 1), background);
            draw.FillRect(new(0, h - 1, w, 1), menus.BorderColor ?? Line);
            float x = w / 2 - 2, y = h / 2;
            draw.StrokeRoundedRect(new(x - 3, y - 7, 6, 9), 3, 1.6f, Muted);
            draw.FillRoundedRect(new(x - 5, y - 2, 10, 8), 1.5f, Muted);
            draw.FillRoundedRect(new(x - 1, y, 2, 4), 1, background);
        }
    }

    internal static TextBlock Text(string text,float size=14,Color? ink=null,bool wrap=true) =>
        new() {Text=text,FontSize=size,Foreground=ink??Body,Wrap=wrap,VerticalContentAlignment=Alignment.Center};
    internal static Panel Stack(float gap,params Control[] items) => new Panel {Spacing=gap}.Add(items);
    internal static Panel Bar(float gap,params Control[] items) =>
        new Panel {Spacing=gap,Orientation=Orientation.Horizontal,VerticalAlignment=Alignment.Center}.Add(items);
    internal static Grid Columns(string spec,params Control[] items)
    {
        var grid=new Grid {ColumnSpec=spec,ColumnSpacing=8};
        for (int i=0;i<items.Length;i++)
        {
            Grid.SetColumn(items[i],i);
            grid.Add(items[i]);
        }
        return grid;
    }
    internal static Border Rule() => new() {Height=1,BackgroundColor=Line};
    internal static Border Surface(Control child,int padding=14,Color? fill=null,bool outline=true) =>
        new() {Child=child,Padding=new(padding),CornerRadius=7,BackgroundColor=fill??Paper,
            BorderColor=Line,BorderThickness=outline?1:0};
    internal static Grid Heading(string icon,string title,float size=17) =>
        Columns("22,*",DesktopIcons.Create(icon,20),Text(title,size,Ink));

    internal static Button Command(string label,Action? run=null,bool primary=false)
    {
        var b=new Button {Text=label,AccessibleName=label,Height=35,Padding=new(12,4),FontSize=14,
            HorizontalContentAlignment=Alignment.Center,VerticalContentAlignment=Alignment.Center,
            HorizontalAlignment=Alignment.Stretch,BorderThickness=1,CornerRadius=5,
            NormalColor=primary?Accent:Paper,BorderColor=primary?Accent:Edge,
            Foreground=primary?Paper:Ink,HoverColor=primary?AccentHover:Tint,
            PressedColor=primary?AccentPressed:Line};
        if (run!=null) b.Click+=(_,_)=>run();
        return b;
    }
    internal static Color AccentHover => Application.Current?.Theme.Get(Theme.Keys.AccentHover) ?? Color.FromRgb(0x075599);
    internal static Color AccentPressed => Application.Current?.Theme.Get(Theme.Keys.AccentPressed) ?? Color.FromRgb(0x06477F);

    internal static Border Tag(string text,Color? ink=null,Color? fill=null) =>
        new() {Child=Text(text,13,ink??Accent,false),HorizontalAlignment=Alignment.Start,VerticalAlignment=Alignment.Center,
            BackgroundColor=fill??Tint,Padding=new(8,3),CornerRadius=4};

    internal static Border Header(string icon,string title,Control commands)
    {
        var mark=Surface(DesktopIcons.Create(icon,20),6,Paper,false);
        mark.VerticalAlignment=Alignment.Center;
        var label=Text(title,19,Paper,false);
        var space=Columns("32,*,auto",mark,label,commands);
        space.ColumnSpacing=12;
        return new Border {Child=space,BackgroundColor=Ink,Padding=new(14,10)};
    }

    internal static Button Tool(string name,string text,bool primary=false)
    {
        var key=Command(text,primary:primary);
        key.Name=name;
        key.HorizontalAlignment=Alignment.Start;
        key.Padding=new(10,4);
        return key;
    }

    internal static void Section(Panel panel,string icon,string title)
    {
        if (panel.Children.Count>0) panel.Add(new Border {Height=1,Margin=new(0,6),BackgroundColor=Line});
        panel.Add(Heading(icon,title,16));
    }

    internal static Button Link(string text,Action? open,Control face)
    {
        var b=Command(text,open);
        b.Height=null;
        b.HorizontalContentAlignment=Alignment.Stretch;
        b.VerticalContentAlignment=Alignment.Stretch;
        b.Padding=new(0);
        b.BorderThickness=0;
        b.Child=face;
        face.IsHitTestVisible=false;
        return b;
    }

    internal sealed class Wire : Control
    {
        protected override void OnRender(RenderContext draw)
        {
            float y = Bounds.Height/2, width = Bounds.Width;
            if (width < 12) return;
            draw.FillRect(new(3,y-1,width-6,2), Edge);
            draw.FillRoundedRect(new(0,y-3,6,6),3,Accent);
            draw.FillRoundedRect(new(width-6,y-3,6,6),3,Good);
        }
    }

    internal sealed class Branch(bool last) : Control
    {
        protected override void OnRender(RenderContext draw)
        {
            float y=Bounds.Height/2;
            if (Bounds.Width<16 || y<=0) return;
            draw.FillRect(new(6,0,2,last?y+1:Bounds.Height),Edge);
            draw.FillRect(new(6,y-1,Bounds.Width-8,2),Edge);
            draw.FillRoundedRect(new(Bounds.Width-6,y-3,6,6),3,Accent);
        }
    }

    // Connect the numbered markers to their immediate neighbours, even with
    // wrapping labels and uneven row heights. The line is purely decorative.
    internal sealed class SequenceMarker(bool above,bool below,Color ink) : Grid
    {
        protected override void OnRender(RenderContext draw)
        {
            float x=Bounds.Width/2, y=Bounds.Height/2;
            if (above) draw.FillRect(new(x-1,0,2,y),Edge);
            if (below) draw.FillRect(new(x-1,y,2,y),Edge);
            draw.FillRoundedRect(new(x-15,y-15,30,30),15,ink);
        }
    }
    internal static Grid Marker(int number,bool above,bool below,Color? ink=null)
    {
        var track=new SequenceMarker(above,below,ink??Accent) {IsHitTestVisible=false};
        var caption=Text(number.ToString("00"),13,Paper,false);
        caption.HorizontalAlignment=caption.VerticalAlignment=Alignment.Center;
        track.Add(caption);
        return track;
    }

    internal static void Field(Panel panel,string title,Control field,TextBlock? label=null)
    {
        label??=Text(title,14,Muted);
        label.Text=title;
        label.VerticalAlignment=Alignment.Center;
        var row=Columns("76,*",label,field);
        row.RowSpec="auto";
        panel.Add(row);
    }

    // Device and driver windows share a settings rail and a flexible editor /
    // trace split. Preserve the editor and its scroll position during resizes.
    internal static Grid Workbench(Panel commands,Panel settings,Control editorLabel,Control editorActions,
        Control editor,Control traceLabel,Control? traceActions,TextBlock log,TextBlock status,Control? statusAction=null)
    {
        var root=new Grid {RowSpec="auto,*,auto"};
        var header=new Border {Child=commands,Padding=new(10,5),BackgroundColor=Canvas};
        foreach (var button in commands.Children.OfType<Button>())
        {
            var icon=button.Name switch
            {
                "OpenBench" or "OpenDriver" => "open",
                "SaveBench" or "SaveDriver" => "save",
                "ConnectBench" or "ConnectDriver" => "remote",
                "CheckDriver" => "check",
                "PackDriver" => "publish",
                "RunBench" or "RunMethod" => "play",
                "CancelBench" or "StopMethod" => "stop",
                _ => null
            };
            if (icon!=null) DesktopIcons.Attach(button,icon);
        }
        var body=new Grid {ColumnSpacing=12};
        var rail=new ScrollViewer {Content=settings,AccessibleName="配置",HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        var editorBar=Columns("*,auto",editorLabel,editorActions);
        var traceBar=traceActions==null ? traceLabel : Columns("*,auto",traceLabel,traceActions);
        var work=new Grid {RowSpec="auto,1,*,1,auto,1,0.46*"};
        void Add(int row,Control control)
        {
            Grid.SetRow(control,row);
            work.Add(control);
        }
        editorBar.Margin=traceBar.Margin=new(12,6);
        Add(0,editorBar);
        Add(1,Rule());
        Add(2,editor);
        Add(3,Rule());
        Add(4,traceBar);
        Add(5,Rule());
        log.FontSize=14;
        log.Margin=new(12,9);
        log.VerticalAlignment=Alignment.Start;
        Add(6,new Border {BackgroundColor=Soft,Child=new ScrollViewer {Content=log,AccessibleName="通信记录",
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled}});
        var right=Surface(work,0);
        Grid.SetColumn(right,1);
        body.Add(Surface(rail,0),right);
        var canvas=new Border {BackgroundColor=Canvas,Child=body};
        Grid.SetRow(canvas,1);
        status.FontSize=14;
        status.VerticalAlignment=Alignment.Center;
        var footer=statusAction==null ? Columns("*",status) : Columns("*,auto",status,statusAction);
        footer.Padding=new(14,6);
        var strip=new Border {BackgroundColor=Paper,Child=footer};
        Grid.SetRow(strip,2);
        root.Add(header,canvas,strip);
        void Fit(float width)
        {
            bool compact=width<1000;
            body.ColumnSpec=compact?"260,*":width<1250?"292,*":"326,*";
            body.ColumnSpacing=compact?8:12;
            var inset=compact?8:12;
            header.Padding=new(inset,6);
            canvas.Padding=new(inset,0,inset,inset);
            settings.Padding=new(compact?10:16,compact?10:14);
        }
        Fit(1280);
        root.Observe(Control.BoundsProperty,e=>{ if (e.NewValue.Width!=e.OldValue.Width) Fit(e.NewValue.Width); });
        return root;
    }
}
