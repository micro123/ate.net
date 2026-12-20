using Ate.Controls;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Properties;
using static Ate.StudioUi;

namespace Ate;

// Entries are data, not a formatted outline. Group spans come from the same
// model that owns the sequence editor's drag, drop and multi-select semantics.
public sealed record TimelineEntry(string Title, string Detail = "", string? State = null,
    bool Selected = false, bool Disabled = false, Action? Open = null, TimelineEntry[]? Children = null)
{
    internal static TimelineEntry[] Recipe(LabPlan plan, int selected, Action<int> open)
    {
        TimelineEntry Entry(RecipeNode node)
        {
            if (node.Group)
                return new(node.Title, $"{node.End - node.Start} 步", Children: node.Children.Select(Entry).ToArray());
            var step = plan.Sequence[node.Start];
            var item = plan.Library.Single(i => i.Name == step.Item);
            static string Field(string? expression, double value) => string.IsNullOrEmpty(expression)
                ? $"{value:G}" : "=" + expression;
            string argument = Field(step.Bindings?.Argument, step.Argument);
            string low = Field(step.Bindings?.Low, step.Low), high = Field(step.Bindings?.High, step.High);
            string? state = !step.Enabled ? "禁用" : string.IsNullOrEmpty(step.Bindings?.Enabled) ? null : "按条件";
            return new(step.Item, $"参数 {argument}    [{low}, {high}] {item.Unit}", state,
                node.Start == selected, !step.Enabled, () => open(node.Start));
        }
        return new RecipeOutline(plan).Roots.Select(Entry).ToArray();
    }
}

public sealed class StudioTimeline : Panel
{
    public static readonly StyledProperty<TimelineEntry[]> EntriesProperty =
        GuiProperty.Register<StudioTimeline, TimelineEntry[]>(nameof(Entries), new(Array.Empty<TimelineEntry>()));
    public TimelineEntry[] Entries { get => GetValue(EntriesProperty); set => SetValue(EntriesProperty, value); }
    private readonly Border _body = new();

    public StudioTimeline()
    {
        Add(_body);
        Observe(EntriesProperty, change => Rebuild(change.NewValue));
    }

    private void Rebuild(TimelineEntry[] entries)
    {
        int next = 0;
        Panel Branch(TimelineEntry[] items)
        {
            var list = Stack(0);
            for (int i = 0; i < items.Length; i++)
            {
                var item = items[i];
                if (item.Children is { } children)
                {
                    var branch = Branch(children);
                    branch.Margin = new(7,0,0,2);
                    var indicator = new Icon { Source = new SymbolIconSource(Symbol.ChevronDown), IconSize = 14,
                        Foreground = Muted, HorizontalAlignment = Alignment.Center, VerticalAlignment = Alignment.Center };
                    var heading = StudioUi.Columns("16,*,auto,16",DesktopIcons.Create("files",16),
                        StudioUi.Text(item.Title,14,Ink),StudioUi.Text(item.Detail,13,Muted),indicator);
                    heading.ColumnSpacing = 5;
                    heading.RowSpec = "auto";
                    heading.Padding = new(8,5);
                    var key = Link(item.Title, null, heading);
                    key.NormalColor = StudioUi.Canvas;
                    key.AccessibleName = $"收起分组 {item.Title}，{item.Detail}";
                    key.Click += (_,_) =>
                    {
                        branch.Visible = !branch.Visible;
                        indicator.Source = new SymbolIconSource(branch.Visible ? Symbol.ChevronDown : Symbol.Forward);
                        key.AccessibleName = (branch.Visible ? "收起" : "展开") + $"分组 {item.Title}，{item.Detail}";
                    };
                    list.Add(key,branch);
                    continue;
                }
                int number = ++next;
                var title = StudioUi.Text(item.Title,15,item.Disabled ? Muted : Ink);
                var copy = Stack(2, title);
                if (item.Detail != "") copy.Add(StudioUi.Text(item.Detail,13,Muted));
                copy.Margin = new(0,7);
                var marker = Marker(number,i>0 && items[i-1].Children==null,
                    i+1<items.Length && items[i+1].Children==null,item.Disabled ? Muted : Accent);
                string? flag = item.State ?? (item.Selected ? "选中" : null);
                var face = flag == null ? StudioUi.Columns("34,*",marker,copy)
                    : StudioUi.Columns("34,*,auto",marker,copy,Tag(flag,Body,StudioUi.Canvas));
                face.RowSpec = "auto";
                face.Padding = new(0,0,4,0);
                if (item.Open == null) list.Add(face);
                else
                {
                    var key = Link($"第 {number} 步  {item.Title}", item.Open, face);
                    key.Name = "TimelineStep" + number;
                    key.AccessibleName = $"{key.Text}，{item.Detail}，{flag}";
                    if (item.Selected) key.NormalColor = Tint;
                    list.Add(key);
                }
            }
            return list;
        }
        _body.Child = entries.Length == 0 ? StudioUi.Text("还没有步骤",14,Muted) : Branch(entries);
    }
}
