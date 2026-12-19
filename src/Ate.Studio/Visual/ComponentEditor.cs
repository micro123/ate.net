using Ate.Components;
using Ate.Controls;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed partial class VisualDesk
{
    private void PresentNode(Panel list,ComponentLibrary library,ComponentDefinition node)
    {
        list.Add(new TextBlock { Text=node.Title,FontSize=22,Wrap=true,Foreground=Color.FromRgb(0x173550) },
            Hint($"{library.Id}@{library.Version}   /   {node.Key}     ·     " +
                 (node.Stations == 0 ? "跟随工程工位" : $"{node.Stations} 个工位")));
        if (library.Catalog is { } catalog && catalog.Sections.FirstOrDefault(s => s.Node == node.Key) is { } section)
        {
            list.Add(Section($"{catalog.Calculation}    /    {section.Group}    /    第 {node.Clause} 项"),
                Hint($"检测方法 §{section.Method}    技术要求 §{section.Requirement}    " +
                    $"{section.Checks.Length} 条检查    {section.Forms.Length} 种表单"),
                Hint($"适用方式    {string.Join("、",section.Modes)}" + (section.Factory ? "    ·    出厂检验" : "")));
            if (section.Channels.Length != 0) list.Add(Hint("记录通道    " + string.Join("、",section.Channels)));
            if (node.Checklist) list.Add(Hint("检查单与表单判据    ·    无托管依赖"));
            foreach (var form in section.Forms)
                list.Add(Hint(form.Title + "    " + string.Join("、",form.Fields.Select(f => f.Title))));
        }
        if (node.Steps.Length > 0)
        {
            var nodes = new List<NodeGraphNode>();
            var edges = new List<NodeGraphEdge>();
            var steps = node.Steps.Take(40).ToArray();
            foreach (var port in node.Inputs.Where(p => steps.Any(s => s.Arguments.Contains(p.Key))))
            {
                string label = port.Default == null ? port.Title + " · " + port.Type.Unit : port.Title + " " + port.Default;
                nodes.Add(new(port.Key,label,new(0,nodes.Count*80),[new("out",port.Key,true)])
                    { AccentColor=Color.FromRgb(0x526982) });
            }
            foreach (var step in steps)
            {
                var pins = step.Arguments.Select((a,i) => new NodeGraphPort("in" + i,a,false)).ToList();
                pins.Add(new("out",step.Unit,true));
                nodes.Add(new(step.Id,Label(step.Kind),new(230,nodes.Count*100),pins)
                    { AccentColor=Color.FromRgb(ComponentRules.Judges(step.Kind) ? 0x0c806au : 0x2565a8u) });
                for (int i=0;i<step.Arguments.Length;i++)
                    edges.Add(new(step.Id+"_"+i,new(step.Arguments[i],"out"),new(step.Id,"in"+i)));
            }
            foreach (var output in node.Outputs.Where(o => steps.Any(s => s.Id == o.From)))
            {
                string name = "_output." + output.Key;
                nodes.Add(new(name,output.Title,new(460,0),[new("in",output.Key,false)]) { AccentColor=Color.FromRgb(0x724ba0) });
                edges.Add(new(name,new(output.From,"out"),new(name,"in")));
            }
            var graph = new NodeGraph { Data = new NodeGraphData(nodes,edges).Arrange(),Height=254,
                Routing=NodeGraphRouting.AvoidCards,ToolTipText="定义只读，可滚轮缩放" };
            graph.FitOnNextLayout();
            graph.Observe(Control.BoundsProperty,e =>
            {
                if (e.NewValue.Size == e.OldValue.Size) return;
                _dispatcher.TryPost(() =>
                {
                    if (graph.Context == null) return;
                    graph.Height = Math.Clamp(graph.Bounds.Width * .33f,172,254);
                    graph.Fit();
                });
            });
            list.Add(Section(node.Steps.Length > steps.Length ? "内部流程   ·   前 40 步" : "内部流程   ·   只读"),graph);
        }
        if (node.Managed is { } managed)
        {
            var hash = Hint($"SHA-256    {managed.Module.Digest[..16]}…    ·    发布和执行时核对安装版本");
            hash.ToolTipText = managed.Module.Digest;
            list.Add(Section("独立安装的托管算法"),Hint(managed.ToString()),hash);
        }
        if (node.Conditions is { } program)
        {
            list.Add(Section("工况与判定   ·   只读"),
                Hint($"按 {program.Direction} 分组    {program.Points.Length} 个 {program.Coordinate} 坐标    {program.Requirement}"),
                Hint(string.Join("    ",program.Match.Select(p => p.Field + " = " + p.Expected))));
            foreach (var w in program.Windows)
                list.Add(Hint($"{w.Channel}    [{w.FromMs:G}, {w.ToMs:G}) ms    均值  →  {w.Key}"));
            foreach (var group in program.Groups)
                list.Add(Hint($"{group.Title}    {group.Rule}    {group.Steps.Last().Kind}  →  {group.Key}"));
            list.Add(Hint(string.Join("    ",program.Limits.Select(l => $"{l.Choice}   {l.Limit:G}"))));
        }
        list.Add(Section("公开接口"));
        foreach (var input in node.Inputs)
            list.Add(Hint((input.Default == null ? "输入" : "参数") + $"    {input.Title}    {input.Key}    " +
                (input.Default?.ToString() ?? $"{input.Type.Identity}  {input.Type.Unit}")));
        foreach (var output in node.Outputs)
        {
            string display = node.UseViewByDefault && node.View?.Inputs[0].Key == output.Key
                ? "默认组合 · " + node.View.Name : ViewContract.Match(output.Type).Name;
            list.Add(Hint($"输出    {output.Title}    {output.Key}    {output.Type.Identity}  {output.Type.Unit}    {display}"));
        }
        if (node.Report.Length > 0)
            list.Add(Section("报告字段"),Hint(string.Join("    /    ",node.Report.Select(p => p.Label))));
        if (node.View is not { } view) return;
        var page = new ViewPage(view.Key,view.Name,view.Views);
        var ports = view.Inputs.Select(p => p.Port).ToArray();
        // This preview is cropped to the occupied template rows. Give each row its full height.
        int rows = page.Views.Max(v => v.Bounds.Y + v.Bounds.Height);
        var preview = DesignCanvas = new OutputCanvas(page,ports,Domains,layoutRows:rows) { Height=rows*60,Width=720 };
        preview.Show(ViewSamples.Build(ports,"A",false),"A");
        list.Add(Section((node.UseViewByDefault ? "配套视图   ·   整个结果的默认组合" : "配套视图") + "   ·   示例数据，未执行"),
            new ScrollViewer { Height=rows*60+18,Content=preview,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Auto });
    }

    private static CheckBox TemplatePreference(bool enabled,bool active) => new()
    {
        Text="拖入整个结果时使用配套视图", AccessibleName="优先使用配套视图",
        IsChecked=active, IsEnabled=enabled, Height=28,
        ToolTipText="单输入模板可作为默认组合。选取字段或指定基础视图时仍按所选数据展示。"
    };

    private void EditLibrary(Panel board,Panel panel,Extraction source)
    {
        var lib = source.Library;
        var original = lib.Nodes.Single();
        PresentNode(board,lib,original);
        panel.Spacing = 5;
        panel.Add(Section("组件包"));
        TextBox Entry(string label,string value)
        {
            var box = Field(panel,label,value);
            box.AccessibleName=label;
            return box;
        }
        var package = Entry("包标识",lib.Id);
        var version = Entry("版本",lib.Version.ToString());
        var key = Entry("公开节点键",original.Key);
        var title = Entry("节点名称",original.Title);
        var result = original.Outputs[^1];
        var alternatives = Views.Templates.Where(t => t.Inputs.Length == 1 && t.Inputs[0].Accepts(result.Type)).ToArray();
        var choices = new[] { original.View }.OfType<ViewTemplate>().Concat(alternatives).ToArray();
        var captions = choices.Select(t => t == original.View ? "当前配套视图" : t.Name + " · " + t.Key);
        var view = Options(panel,"配套视图",["不附带",..captions],original.View == null ? "不附带" : "当前配套视图");
        ViewTemplate? SelectedView() => view.SelectedIndex > 0 ? choices[view.SelectedIndex-1] : null;
        bool Supported() => SelectedView()?.Inputs.Length == 1;
        var preference = TemplatePreference(Supported(),original.UseViewByDefault);
        view.SelectionChanged += (_,_) => preference.IsEnabled = Supported();
        panel.Add(preference,Section("端口与参数"));
        var inputs = new List<Func<Inlet>>();
        foreach (var pin in original.Inputs)
        {
            var caption = Entry(pin.Key + " · " + pin.Type.Unit,pin.Title);
            var value = pin.Default == null ? null : Entry(pin.Key + " 默认值",N(pin.Default.Number));
            inputs.Add(() => pin with { Title=caption.Text.Trim(), Default=value == null ? null :
                ComponentRules.Numeric(Number(value),pin.Type.Unit) });
        }
        var outputs = original.Outputs.Select(port => Entry(port.Key + " 输出名",port.Title)).ToArray();

        Extraction Read()
        {
            if (ProjectDigest != _extractedFrom) throw new InvalidDataException("工程已改变，请重新提取");
            if (!int.TryParse(version.Text,out int v) || v <= 0) throw new InvalidDataException("版本应为正整数");
            var draft = original with { Key=key.Text.Trim(),Title=title.Text.Trim(),Inputs=inputs.Select(f => f()).ToArray() };
            var defaults = new ComponentCall("",draft.Key,[]);
            var published = original.Outputs.Select((port,i) => port with
            {
                Title=outputs[i].Text.Trim(),Type=ComponentRules.Effective(draft,defaults,port)
            }).ToArray();
            var template = SelectedView();
            if (template != null)
            {
                bool local = template != original.View;
                template = template with
                {
                    Key=draft.Key,Name=draft.Title,
                    Inputs=template.Inputs.Select(i =>
                    {
                        var port = local ? published[^1] : published.Single(p => p.Key == i.Key);
                        return new TemplateInput(port.Key,port.Type);
                    }).ToArray(),
                    Views=template.Views.Select(item => item with
                    {
                        Title=item.Title == original.Title ? draft.Title : item.Title,
                        Binding=item.Binding with { Source=item.Binding.Source with
                            { Instance=local ? published[^1].Key : item.Binding.Source.Instance } }
                    }).ToArray()
                };
            }
            var columns = original.Report.Select(c => c with { Label=published.Single(o => o.Key == c.Output).Title }).ToArray();
            var updated = draft with { Outputs=published,View=template,Report=columns,
                UseViewByDefault=Supported() && preference.IsChecked };
            var library = lib with { Id=package.Text.Trim(),Version=v,Title=draft.Title,Nodes=[updated] };
            library.Validate();
            return source with { Library=library };
        }
        void Apply(bool attach)
        {
            var draft = Read();
            if (!attach) { SaveLibrary(draft.Library); return; }
            var next = draft.Selection.Length == 0 ? Project.Reference(draft.Library) : draft.Apply(Project);
            ResetLibraries();
            _libraryId = draft.Library.Id;
            Page = draft.Selection.Length == 0 ? "工程引用" : "测试序列";
            Edit(next,draft.Selection.LastOrDefault());
            Status = $"已引用 {draft.Library.Pin()}    可在工程引用中导出锁定版本";
        }
        panel.Add(Row("更新预览",() => Guard(() => BeginLibraryEdit(Read()))),
            Row("导出组件包",() => Guard(() => Apply(false))),
            Key(source.Selection.Length == 0 ? "加入工程引用" : "引用并替换所选",() => Guard(() => Apply(true))));
        Status = "组件草稿   ·   仅导出定义与默认参数，实际输入由工程提供";
    }
}
