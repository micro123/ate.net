using Ate.Components;
using Ate.Controls;
using Ate.Outputs;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

public sealed partial class VisualDesk
{
    private static TextBox[] ViewFields(Panel panel,string label,params string[] values)
    {
        var row = new Grid { ColumnSpec=string.Join(",",values.Select(_ => "*")),ColumnSpacing=6,Height=32 };
        var boxes = values.Select((text,i) =>
        {
            var box = new TextBox { Text=text,AccessibleName=label+" "+(i+1) };
            Grid.SetColumn(box,i);
            row.Add(box);
            return box;
        }).ToArray();
        panel.Add(Section(label),row);
        return boxes;
    }

    private void ComponentGroup(Panel props,ViewPage page,PageView item,TemplateOrigin origin)
    {
        var targets=ComponentViews.Targets(Project,origin).ToArray();
        if (targets.Length==0) { props.Add(Hint("没有可用实例，请检查组件引用")); return; }
        var names=targets.Select(b => b.Title+" · "+b.Id).ToArray();
        int current=Array.FindIndex(targets,b => b.Id==item.Binding.Source.Instance);
        var to=Options(props,"组合实例",names,names[Math.Max(0,current)]);
        to.AccessibleName="组合实例";
        string[] slots=["保留各视图工位","跟随当前工位",..Project.Operation.Order.Select(s => "固定工位 "+s)];
        var station=Options(props,"组合工位",slots,slots[0]);
        station.AccessibleName="组合工位";
        props.Add(Row("整组重新绑定",() => Guard(() =>
        {
            string? slot=station.SelectedIndex switch
            {
                0 => null,1 => "",_ => Project.Operation.Order[station.SelectedIndex-2].ToString()
            };
            var updated=Project.RebindGroup(page,origin.Group,targets[to.SelectedIndex].Id,slot);
            var selected=updated.Views.Single(v => v.Id==item.Id).Binding;
            _designSource=selected.Source with { Station="" };
            _fieldPath=selected.Field;
            SavePage(updated,item.Id);
        })));
    }

    private void ViewProperties(Panel props,OutputPort[] ports,PageView? item)
    {
        var page = CurrentPage;
        props.Spacing = 4;
        void PageSettings()
        {
            var name = Field(props,"页面名称",page.Name);
            props.Add(Row("保存页面名称",() => Guard(() => SavePage(page with { Name=name.Text.Trim() }))));
            if (Views.Pages.Length == 0) return;
            props.Add(Row("移除本页",() => Guard(() =>
            {
                var pages = Views.Pages.Where(p => p.Id != page.Id).ToArray();
                SelectPage(Math.Max(0,_pageIndex - 1));
                Edit(Project.WithDisplay(pages.Length == 0 && Views.Templates.Length == 0 ? null : Views with { Pages=pages }));
            })));
        }
        if (item == null)
        {
            props.Add(Section("空白画布"),new TextBlock { Text="先选择一个公开输出，再添加匹配的视图。",Wrap=true,FontSize=14 });
            PageSettings();
            return;
        }
        var names = page.Views.Select(v => v.Title + "  ·  " + v.Id).ToArray();
        var select = Options(props,"所选视图",names,names[Array.IndexOf(page.Views,item)]);
        select.SelectionChanged += (_,_) => DeferDesign(() => ShowWidget(page.Views[select.SelectedIndex].Id));
        var binding = item.Binding;
        var a = binding.Source;
        var port = ports.SingleOrDefault(p => p.Instance == a.Instance && p.Output == a.Output);
        var pick = port == null ? null : Picks(port).FirstOrDefault(p => p.Path == binding.Field);
        string path = $"{a.Instance} / {a.Output}" + (binding.Field == "" ? "" : " / " + binding.Field);
        props.Add(new TextBlock { Text=path,ToolTipText=path,Wrap=true,FontSize=13,Foreground=Color.FromRgb(0x45657D) });
        void Rebind()
        {
            var source = ports.Single(p => p.Address() == _designSource);
            var selected = Picks(source).Single(p => p.Path == _fieldPath);
            var next = BindField(source,selected,a.Station);
            var mode = ViewCatalog.Match(selected.Type,item.View,item.Version);
            ChangeView(item with { Binding=next,View=mode.Key,Version=mode.Version,Origin=null });
        }
        void Remove()
        {
            var used = page.Views.FirstOrDefault(v => v.Binding.Rows?.Any(r => r.SelectedBy == item.Id) == true);
            if (used != null) throw new InvalidDataException($"请先解除 {used.Title} 的选行绑定");
            SavePage(page with { Views=page.Views.Where(v => v != item).ToArray() },"");
        }
        if (item.Origin is { } origin)
        {
            props.Add(Section($"模板 {origin.Template}   v{origin.Version}"));
            if (origin.Package!="") ComponentGroup(props,page,item,origin);
            props.Add(Row("拆分为本地视图",() => Guard(() => SavePage(page with
                {
                    Views=page.Views.Select(v => v.Origin?.Group == origin.Group ? v with { Origin=null } : v).ToArray()
                }))));
        }
        props.Add(Row("重新绑定左侧字段",() => Guard(Rebind)));
        if (pick == null || port == null)
        {
            props.Add(Section("字段已删除或不可见"), Row("删除视图",() => Guard(Remove)));
            PageSettings();
            return;
        }
        var choices = ViewCatalog.Choices(pick.Type);
        string[] modes = choices.Select(m => m.Name).ToArray();
        int at = choices.ToList().FindIndex(m => m.Key == item.View && m.Version == item.Version);
        var mode = Options(props,"基础视图",modes,at < 0 ? "" : modes[at]);
        mode.AccessibleName = "基础视图";
        var title = Field(props,"标题",item.Title);
        var stations = new[] { "跟随当前工位" }.Concat(Project.Operation.Order.Select(s => "固定工位 "+s)).ToArray();
        var station = Options(props,"工位",stations,a.Station == "" ? stations[0] : "固定工位 "+a.Station);
        var rows = new List<Func<RowSelection>>();
        foreach (var (table,t) in Tables(port,pick.Path))
        {
            var prior = binding.Rows?.FirstOrDefault(r => r.Table == table);
            var matches = page.Views.Where(v => v.View == "table" && v.Binding.Field == table &&
                v.Binding.Source.Instance == a.Instance && v.Binding.Source.Output == a.Output).ToArray();
            string[] links = matches.Select(v => "跟随 " + v.Title + " · " + v.Id).Concat(t.StableRows ? ["固定行键"] : Array.Empty<string>()).ToArray();
            if (links.Length == 0) { props.Add(Section("请添加 " + table + " 对应的表格")); continue; }
            int index = Array.FindIndex(matches,v => v.Id == prior?.SelectedBy);
            var row = Options(props,"选行 · " + t.Key,links,prior?.Fixed.Length > 0 && t.StableRows ? links[^1] :
                links[Math.Max(0,index)]);
            var key = new TextBox { Height=32,Text=prior?.Fixed ?? "",AccessibleName="固定行键",ToolTipText="输入原始且跨批稳定的行键" };
            key.Visible = t.StableRows && row.SelectedIndex == matches.Length;
            row.SelectionChanged += (_,_) => key.Visible = t.StableRows && row.SelectedIndex == matches.Length;
            props.Add(key);
            rows.Add(() => key.Visible ? new(table,Fixed:key.Text.Trim()) : new(table,matches[row.SelectedIndex].Id));
        }
        TextBox[]? window = null;
        ComboBox? axis = null;
        int rangeStart = props.Children.Count;
        if (pick.Type.Trace)
        {
            window = ViewFields(props,"显示范围 · 留空查看全部",
                binding.Window is { } from ? N(from.Start) : "",binding.Window is { } to ? N(to.End) : "");
            axis = Options(props,"横轴",pick.Type.TimeAxis ? ["s","ms"] : ["#"],binding.Window?.Unit ?? "s");
        }
        var timeFields = props.Children.Skip(rangeStart).ToArray();
        var precision = pick.Type.Trace || pick.Type.Numeric || pick.Type.Kind == OutputKind.Table ?
            Field(props,"小数位 · 留空自动",item.Precision?.ToString() ?? "") : null;
        var r = item.Bounds;
        var location = ViewFields(props,"列 / 行 · 从 1 开始",(r.X+1).ToString(),(r.Y+1).ToString());
        var size = ViewFields(props,"宽度 / 高度 · 格",r.Width.ToString(),r.Height.ToString());
        List<(ViewColumn Field,CheckBox Use)> columns = [];
        if (pick.Type.Kind is OutputKind.Record or OutputKind.Table)
        {
            props.Add(Section("可见字段"));
            var keys = (binding.Columns ?? []).Select(c => c.Key).Concat(pick.Type.VisibleFields.Select(f => f.Key)).Distinct();
            foreach (var key in keys)
            {
                var field = pick.Type.VisibleFields.SingleOrDefault(f => f.Key == key);
                if (field == null) { props.Add(Section(key + " 不再公开，请重新绑定")); continue; }
                var box = new CheckBox { Text=field.Title,Height=26,IsChecked=binding.Columns?.Any(c => c.Key == key) ?? true };
                props.Add(box);
                columns.Add((new(key,ValueSignature.Of(field.Type)),box));
            }
        }
        var hint = new TextBlock { Wrap=true,FontSize=13,Foreground=Color.FromRgb(0x47647F) };
        void Hint()
        {
            var choice = choices[mode.SelectedIndex];
            foreach (var c in timeFields) c.Visible = choice.Key is "samples" or "trend";
            hint.Text = $"{choice.Name}    至少 {choice.Width} × {choice.Height} 格" +
                (!pick.Type.Trace ? "" : choice.Key == "cursor" ? "    跟随游标" :
                    choice.Key is "samples" or "trend" or "alerts" ? "    原始样本" : "    始终显示末次读数");
        }
        mode.SelectionChanged += (_,_) => Hint();
        Hint();
        void Apply()
        {
            var next = choices[mode.SelectedIndex];
            string slot = station.SelectedIndex == 0 ? "" : Project.Operation.Order[station.SelectedIndex-1].ToString();
            ViewWindow? visible = null;
            if (window != null && next.Key is "trend" or "samples" && window.Any(box => box.Text != ""))
                visible = new(Number(window[0]),Number(window[1]),(string)axis!.SelectedItem!);
            static int Integer(TextBox box) => int.TryParse(box.Text,out int n) && n is >= 0 and <= 12 ? n :
                throw new InvalidDataException("位置、宽高及小数位应为范围内的整数");
            var revised = binding with
            {
                Source=a with { Station=slot },Window=visible, Rows=rows.Count == 0 ? null : rows.Select(f => f()).ToArray(),
                Columns=columns.Count == 0 || pick.Type.Kind == OutputKind.Record && columns.All(c => c.Use.IsChecked) ?
                    null : columns.Where(c => c.Use.IsChecked).Select(c => c.Field).ToArray()
            };
            ChangeView(item with
            {
                Title=title.Text.Trim(),View=next.Key,Version=next.Version,Binding=revised,
                Precision=precision == null || precision.Text == "" ? null : Integer(precision),
                Bounds=new(Integer(location[0])-1,Integer(location[1])-1,Integer(size[0]),Integer(size[1]))
            });
        }
        var apply = Key("应用视图",() => Guard(Apply));
        apply.Foreground = Color.White;
        apply.NormalColor = Color.FromRgb(0x075FAB);
        apply.HoverColor = Color.FromRgb(0x075599);
        props.Add(hint,apply,Row("删除视图",() => Guard(Remove)));
        PageSettings();
    }
}
