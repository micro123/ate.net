using Ate.Controls;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Properties;
using static Ate.StudioUi;

namespace Ate;

public sealed class BenchSnapshot
{
    internal string? Source { get; }
    internal ConsoleViewModel Model { get; }
    internal LabPlan? Plan { get; }
    internal string Note { get; } = "";

    internal BenchSnapshot(string? source, ConsoleViewModel model)
    {
        Source = source;
        Model = model;
        if (source == null) { Note = "单仪表模拟台架"; return; }
        try { Plan = LabPlan.Parse(source); }
        catch (InvalidDataException ex) { Note = ex.Message; }
    }
}

// The dock is typically only 240–340 DIP wide. Keep all three destinations
// visible and use the remaining height for just the active list.
public sealed class BenchNavigator : Grid
{
    public static readonly StyledProperty<BenchSnapshot?> SourceProperty =
        GuiProperty.Register<BenchNavigator, BenchSnapshot?>(nameof(Source), new(null));
    public BenchSnapshot? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    private readonly Border _product = new();
    private readonly Grid _tabs = new() {ColumnSpec="*,1.25*,*", ColumnSpacing=3};
    private readonly Button[] _keys = new Button[3];
    private readonly ScrollViewer _list = new() {HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
    private int _section;

    public BenchNavigator()
    {
        RowSpec = "auto,auto,*";
        RowSpacing = 6;
        SetRow(_tabs,1);
        SetRow(_list,2);
        Add(_product,_tabs,_list);
        for (int i = 0; i < 3; i++)
        {
            int section = i;
            var key = _keys[i] = Command("",()=>Display(section));
            key.Name = "BenchTab" + section;
            key.Height = 31;
            key.Padding = new(2,1);
            key.FontSize = 13;
            key.BorderThickness = 0;
            SetColumn(key,i);
            _tabs.Add(key);
        }
        Observe(SourceProperty, change => Bind(change.NewValue));
    }

    private void Bind(BenchSnapshot? source)
    {
        _tabs.Visible = _product.Visible = source?.Plan != null;
        if (source?.Plan is not { } lab)
        {
            var empty = Stack(9, Heading("bench", source?.Source == null ? "单仪表模拟台架" : "台架配置待修正"));
            if (source?.Source != null)
                empty.Add(StudioUi.Text(source.Note,13,Danger),Command("打开 lab.json",()=>source.Model.OpenDocument(3)));
            else empty.Add(StudioUi.Text("打开多仪器工程后，可查看接线与执行序列。",14,Muted));
            _list.Content = empty;
            return;
        }
        var summary = Stack(4,StudioUi.Columns("*,auto",
            StudioUi.Text(lab.Product,16,Ink),StudioUi.Text($"{lab.Nominal:G} V    {lab.Resistance:G} Ω",14,Muted)));
        if (lab.UnseatedStation != "") summary.Add(StudioUi.Text("工装未就位    " + lab.UnseatedStation,13,Danger));
        _product.Child = summary;
        _keys[0].Text = $"接线 {lab.Routes.Length}";
        _keys[1].Text = $"测试项 {lab.Library.Length}";
        _keys[2].Text = $"序列 {lab.Sequence.Length}";
        Display(_section);
    }

    private void Display(int section)
    {
        if (Source?.Plan is not { } lab) return;
        _section = section;
        var model = Source.Model;
        for (int i=0; i<_keys.Length; i++)
        {
            var key = _keys[i];
            key.NormalColor = section == i ? Accent : StudioUi.Canvas;
            key.Foreground = section == i ? Paper : Body;
            key.HoverColor = section == i ? AccentHover : Tint;
            key.PressedColor = section == i ? AccentPressed : Line;
            key.AccessibleName = key.Text + (section == i ? "，当前视图" : "");
        }
        var rows = Stack(0);
        void Row(string name, string description, Action open, Control content)
        {
            var link = Link(name, open, content);
            link.AccessibleName = description;
            link.ToolTipText = description;
            link.Padding = new(4,8);
            rows.Add(link,Rule());
        }
        if (section == 0)
        {
            foreach (var (route,n) in lab.Routes.Select((r,i)=>(r,i)))
            {
                var wire = StudioUi.Columns("*,28,1.35*",StudioUi.Text(route.Role,15,Ink),
                    new Wire(),StudioUi.Text(route.Driver + " / " + route.Channel,14,Accent));
                var resource = StudioUi.Columns("*,auto",StudioUi.Text(route.Resource,13,Muted),Tag(route.Unit,Good,Mint));
                Row("接线 " + route.Role,$"编辑 {route.Role}，驱动 {route.Driver}，通道 {route.Channel}，资源 {route.Resource}",
                    ()=>model.InspectRouteAt(n),Stack(3,wire,resource));
            }
            if (lab.Routes.Length == 0) rows.Add(StudioUi.Text("还没有设备接线",14,Muted),
                Command("打开台架配置",()=>model.OpenDocument(3)));
        }
        else if (section == 1)
        {
            foreach (var (item,n) in lab.Library.Select((item,i)=>(item,i)))
            {
                var title = StudioUi.Columns("20,*,auto",DesktopIcons.Create("library",17),
                    StudioUi.Text(item.Name,15,Ink),Tag(item.Unit,Good,Mint));
                var function = StudioUi.Columns("1.25*,24,*",StudioUi.Text(item.Role + "." + item.Command,13,Muted),
                    new Wire(),StudioUi.Text(item.Method,13,Accent));
                Row("测试项 " + item.Name,$"打开测试项 {item.Name}，命令 {item.Role}.{item.Command}，方法 {item.Method}",
                    ()=>model.InspectItemAt(n),Stack(4,title,function));
            }
            if (lab.Library.Length == 0) rows.Add(StudioUi.Text("还没有测试项",14,Muted),
                Command("打开测试项库",()=>model.InspectItemAt(-1)));
        }
        else if (lab.Sequence.Length != 0)
            rows.Add(new StudioTimeline {Entries=TimelineEntry.Recipe(lab,-1,model.OpenSequenceAt)});
        else rows.Add(StudioUi.Text("还没有步骤",14,Muted), Command("编排序列",()=>model.OpenSequenceAt(0)));
        _list.Content = rows;
        _list.VerticalOffset = 0;
    }
}

// Keep labels at reading size even when the preview is too small for the full graph.
public sealed class BenchConnections : Panel
{
    public static readonly StyledProperty<BenchSnapshot?> SourceProperty =
        GuiProperty.Register<BenchConnections,BenchSnapshot?>(nameof(Source),new(null));
    public BenchSnapshot? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty,value); }
    private readonly Border _body = new();

    public BenchConnections()
    {
        Add(_body);
        Observe(SourceProperty, change => _body.Child = Build(change.NewValue));
    }

    private static Control Build(BenchSnapshot? source)
    {
        if (source?.Plan is not { } lab || lab.Routes.Length==0)
            return StudioUi.Text("暂无设备接线",14,Muted);
        var rows=Stack(5);
        SignalNetwork network;
        try { network = lab.Network ?? SignalNetwork.Suggest(lab); }
        catch (InvalidDataException e) { return StudioUi.Text(e.Message,14,Danger); }
        foreach (var route in lab.Routes)
        {
            var cable = network.Cables.FirstOrDefault(c=>c.Role==route.Role);
            var device=Surface(Stack(2,StudioUi.Text(route.Role,15,Ink),
                StudioUi.Text(route.Channel+"    "+route.Unit,13,Muted)),8);
            var dut=Surface(Stack(2,StudioUi.Text(cable?.Net??"未连接",15,Accent),
                StudioUi.Text("DUT    "+lab.Product,13,Muted)),8,Tint,false);
            var row=StudioUi.Columns("*,38,*",device,cable==null?new Border():new Wire(),dut);
            row.ColumnSpacing=0;
            row.RowSpec="auto";
            rows.Add(row);
        }
        return rows;
    }
}
