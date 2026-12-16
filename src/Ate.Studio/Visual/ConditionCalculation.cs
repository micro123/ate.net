using Ate.Components;
using Ate.Controls;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private Func<ConditionProgram> ConditionGroups(Panel list,OutputType table,ConditionProgram program)
    {
        BlockKind[] operations = [BlockKind.Add,BlockKind.Subtract,BlockKind.Multiply,BlockKind.Divide,BlockKind.Ratio,
            BlockKind.Lesser,BlockKind.Greater];
        string[] descriptions=operations.Select(ScalarMath.Formula).ToArray();
        var windows=program.Windows.ToDictionary(w => w.Key,w => table.Field(w.Channel).Type.Unit);
        list.Add(Hint("每个方向独立计算。A 和 B 可连接窗口均值或上一步的结果，百分比运算已乘 100。"));
        Func<GroupReduction> Editor(GroupReduction group)
        {
            var match=DraftField("分组 "+group.Key,group.Match);
            list.Add(Section(group.Title+"   ·   "+group.Key),PcsLine("1.15*,3.6*",PcsCell(program.Direction+"  ="),match));
            const string columns="1.15*,1.2*,1.3*,1.2*,0.6*";
            var content=new EditableRows { Spacing=4 };
            var rule=Hint("");
            list.Add(PcsBand(SpecLine(columns,["输出键","输入 A","运算","输入 B","单位"])),content,rule);
            var steps=group.Steps.ToList();
            var inputs=new List<Func<Formula>>();
            Formula[] ReadSteps()
            {
                var units = new Dictionary<string,string>(windows);
                var updated = inputs.Select(f => f()).ToArray();
                for (int i=0;i<updated.Length;i++)
                {
                    var op=updated[i];
                    var unit=ScalarMath.Unit(op.Kind,units[op.Arguments[0]],units[op.Arguments[1]]);
                    if (unit.Length > 64) throw new InvalidDataException(op.Id + " 运算结果单位过长");
                    units.Add(op.Id,unit);
                    updated[i]=op with { Unit=unit };
                }
                return updated;
            }
            string Describe(Formula[] updated)
            {
                var names=program.Windows.ToDictionary(w => w.Key,w => w.Channel);
                foreach (var f in updated)
                {
                    string a=names[f.Arguments[0]],b=names[f.Arguments[1]];
                    var format=ScalarMath.Formula(f.Kind).Replace("A","{0}").Replace("B","{1}");
                    string expression=string.Format(format,a,b);
                    if (f.Id == group.Value)
                    {
                        if (expression.Length <= 64) return expression;
                        string compact=string.Format(format,f.Arguments[0],f.Arguments[1]);
                        return compact.Length <= 64 ? compact : "分组计算 · " + updated.Length + " 步";
                    }
                    names[f.Id]=expression.Length > 62 ? f.Id : "("+expression+")";
                }
                throw new InvalidDataException("末项计算缺少结果");
            }
            void Render()
            {
                foreach (var child in content.Children.ToArray()) content.Remove(child);
                inputs.Clear();
                var summaries=new List<TextBlock>();
                void Preview()
                {
                    try
                    {
                        var output=ReadSteps();
                        for (int i=0;i<output.Length;i++) summaries[i].Text=output[i].Unit;
                        rule.Text=Describe(output);
                    }
                    catch (InvalidDataException e)
                    {
                        foreach (var unit in summaries) unit.Text="—";
                        rule.Text=e.Message;
                    }
                }
                var names=windows.Keys.ToList();
                foreach (var step in steps)
                {
                    var options=names.ToArray();
                    string prefix=group.Key+" "+step.Id+" ";
                    var a=DraftOptions(prefix+"A",options,Array.IndexOf(options,step.Arguments[0]));
                    var b=DraftOptions(prefix+"B",options,Array.IndexOf(options,step.Arguments[1]));
                    var op=DraftOptions(prefix+"运算",descriptions,Array.IndexOf(operations,step.Kind));
                    var unit=PcsCell(step.Unit);
                    summaries.Add(unit);
                    content.Add(PcsLine(columns,PcsCell(step.Id),a,op,b,unit));
                    inputs.Add(() => step with { Kind=operations[op.SelectedIndex],
                        Arguments=[options[a.SelectedIndex],options[b.SelectedIndex]] });
                    foreach (var select in new[] { a,b,op }) select.SelectionChanged += (_,_) => Preview();
                    names.Add(step.Id);
                }
                Preview();
            }
            Render();
            void ChangeSteps(bool add)
            {
                var next = ReadSteps().ToList();
                if (add)
                {
                    if (next.Count >= 32) throw new InvalidDataException("每组最多 32 步");
                    string id=FreeKey("term",windows.Keys.Concat(next.Select(s => s.Id)));
                    var field=windows.Keys.First();
                    next.Insert(next.Count-1,new(id,BlockKind.Add,[field,field],windows[field]));
                }
                else
                {
                    if (next.Count < 2) throw new InvalidDataException("至少保留一项计算");
                    string last=next[^2].Id;
                    if (program.Validity.Any(v => v.Key == last) || next[^1].Arguments.Contains(last))
                        throw new InvalidDataException("有效性检查或结果仍引用 " + last);
                    next.RemoveAt(next.Count-2);
                }
                steps=next;
                Render();
            }
            list.Add(PcsLine("*,*",
                Row("＋  在结果前添加运算",() => Guard(() => ChangeSteps(true))),
                Row("移除末个中间量",() => Guard(() => ChangeSteps(false)))));
            return () =>
            {
                var formulas=ReadSteps();
                bool edited=formulas.Length != group.Steps.Length || formulas.Where((s,i) =>
                    s.Kind != group.Steps[i].Kind || !s.Arguments.SequenceEqual(group.Steps[i].Arguments)).Any();
                return group with { Match=match.Text.Trim(), Steps=formulas,Rule=edited ? Describe(formulas) : group.Rule };
            };
        }
        var groups=program.Groups.Select(Editor).ToArray();
        return () => program with { Groups=groups.Select(f => f()).ToArray() };
    }

    private Func<ComponentLibrary> ConditionViews(Panel list,ConditionDraft draft)
    {
        var library=draft.Library;
        var node=library.Nodes[0];
        var output=node.Outputs.Single();
        var templates=new[] { node.View,draft.OriginalView }.OfType<ViewTemplate>().DistinctBy(v => v.Key).ToArray();
        var choices=templates.Concat(Views.Templates.Where(v => v.Inputs.Length == 1 &&
            v.Inputs[0].Accepts(output.Type))).ToArray();
        var names=choices.Select((v,i) => (i<templates.Length ? "" : "工程 · ")+v.Name+" · "+v.Key).ToArray();
        var select=DraftOptions("配套视图",["不附带",..names],Array.FindIndex(choices,v => v.Key == node.View?.Key)+1);
        var preference=TemplatePreference(node.View != null,node.UseViewByDefault);
        list.Add(PcsLine("1*,3*",PcsCell("配套视图"),select),preference);
        var sample=draft.Result;
        if (sample != null)
            list.Add(Section("仿真试算    "+sample.Summary+"    ·    未写入运行档案"));
        else list.Add(Section("示例预览    ·    未执行计算"));
        if (node.View is { } view)
        {
            var page = new ViewPage(view.Key,view.Name,view.Views);
            var ports = view.Inputs.Select(i => i.Port).ToArray();
            var canvas = DesignCanvas = new OutputCanvas(page,ports) { Height=480,Width=720 };
            canvas.Show(sample == null ? ViewSamples.Build(ports,"A",false) :
                new OutputFrame(sample.Output.Identity.Batch,[sample.Output]),"A");
            list.Add(new ScrollViewer { Height=view.Views.Max(v => v.Bounds.Y+v.Bounds.Height)*60+18,
                Content=canvas,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Auto });
        }
        list.Add(Section("报告明细"),
            Hint("保留全部均值、逐组计算、极值工况、限值和待复核原因。视图中的筛选与显示范围不改变报告。"));
        if (sample != null)
        {
            const string cols="2.1*,1*,1.4*,0.7*";
            list.Add(PcsBand(SpecLine(cols,["测量","数值","依据","结果"])));
            foreach (var line in sample.Result.Lines)
                list.Add(SpecLine(cols,[line.Name,line.Reading,line.Rule,line.Status]));
        }
        ComponentLibrary Read()
        {
            var selected=select.SelectedIndex == 0 ? null : choices[select.SelectedIndex-1];
            if (selected != null && !templates.Contains(selected))
            {
                selected=selected with
                {
                    Inputs=[new(output.Key,output.Type)],
                    Views=selected.Views.Select(v => v with
                    {
                        Binding=v.Binding with { Source=v.Binding.Source with { Instance=output.Key } }
                    }).ToArray()
                };
            }
            return library with { Nodes=[node with { View=selected,
                UseViewByDefault=selected != null && preference.IsChecked }] };
        }
        // Rebuilding a complete canvas inside a property notification exceeds the GUI change budget.
        select.SelectionChanged += (_,_) => _dispatcher.TryPost(() =>
        {
            if (_conditionEdit != draft || select.Context == null || draft.Library != library) return;
            Guard(() =>
            {
                draft.Apply(Read());
                Refresh();
            });
        });
        return Read;
    }
}
