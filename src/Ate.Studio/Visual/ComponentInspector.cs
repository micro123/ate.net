using Ate.Components;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed partial class VisualDesk
{
    private Grid? ComponentProperties(Panel panel,Block block,TextBox title)
    {
        var call = block.Component!;
        var node = Project.ResolveComponent(call);
        var locked = Project.Libraries!.Single(l => l.Pin.Id == call.Package);
        panel.Add(Row($"{locked.Pin}  /  {node.Key}",() => Guard(() => ShowLibrary(call.Package,node.Key))));
        panel.Spacing = 5;
        var read = new List<Func<Connection?>>();
        Action? editorChanged = null;
        bool inspection = block.IsPcsItem() && Project.Inspections?.Package == call.Package;
        if (inspection)
        {
            var item = PcsCatalog.Resolve(block);
            var table = Project.Tables!.Single(t => t.Key == call.Inputs.Single(i => i.Key == "records").Table);
            void Open(string page) => Guard(() => { _pcsNumber = item.Number; _caseId = ""; ShowPcs(page); });
            panel.Add(Section($"检测方法 §{item.Method}    要求 §{item.Requirement}"),
                Hint($"已绑定方案记录    {table.Records.Length} / {table.Rows.Items.Count} 组"),
                Row("编辑工况表",() => Open("工况表")),Row("填写检查证据",() => Open("检查证据")));
            if (InspectionSectionFor(item.Number)!.Forms.Length != 0) panel.Add(Row("专项读数",() => Open("专项读数")));
        }
        foreach (var input in inspection ? Array.Empty<Inlet>() : node.Inputs)
        {
            var bound = call.Inputs.SingleOrDefault(i => i.Key == input.Key);
            var label = input.Title + (input.Type.Unit == "" ? "" : $"  ({input.Type.Unit})");
            if (input.Default == null)
            {
                if (input.Type.Kind == OutputKind.Table)
                {
                    var available = (Project.Tables ?? []).Where(t => ComponentRules.SameType(t.Type,input.Type)).ToArray();
                    var names = available.Select(t => $"{t.Title} · {t.Rows.Items.Count} 行  ({t.Key})").ToArray();
                    int selected = Array.FindIndex(available,t => t.Key == bound?.Table);
                    var table = Options(panel,label,["未绑定记录表",..names],selected < 0 ? "" : names[selected]);
                    table.AccessibleName = input.Key;
                    read.Add(() => table.SelectedIndex <= 0 ? null : new(input.Key,Table:available[table.SelectedIndex-1].Key));
                    if (CanSimulatePower(node) && input.Key == node.Conditions!.Input)
                    {
                        panel.Add(Row("载入仿真工况",() => Guard(() => AttachPower(block.Id,PowerExample(node,call,default)))),
                            Row("从工程导入效率工况",() => Guard(() =>
                            {
                                if (Choose?.Invoke() is not { } path) return;
                                var source = VisualProject.Read(path).InspectionPlan() ?? throw new InvalidDataException("请选择含检测方案的工程");
                                AttachPower(block.Id,source);
                            })));
                    }
                    continue;
                }
                var choices = ComponentRules.Candidates(Project,block,input).ToArray();
                var items = choices.Select(p => $"{p.Title} · {p.Instance}" + (p.Output == "" ? "" : "/" + p.Output)).ToArray();
                int index = Array.FindIndex(choices,p => p.Instance == bound?.Source && p.Output == bound.Output);
                string none = bound?.Value != null ? "工程数据 · " + input.Key :
                    bound == null ? "未连接" : "失效 · " + bound.Source + " / " + bound.Output;
                var combo = Options(panel,label,[none,..items],index < 0 ? none : items[index]);
                combo.AccessibleName = input.Key;
                read.Add(() => combo.SelectedIndex <= 0 ? (index < 0 ? bound : null) :
                    new(input.Key,choices[combo.SelectedIndex-1].Instance,choices[combo.SelectedIndex-1].Output));
                continue;
            }
            TestValue current = bound?.Value ?? input.Default;
            Connection? Value(TestValue value)
            {
                input.Check(value);
                return value.Equals(input.Default) ? null : new(input.Key,Value:value);
            }
            try
            {
                if (Domains.CreateEditor(locked.Pin,node.Key,input.Key,current,() => editorChanged?.Invoke()) is { } editor)
                {
                    if (editor.Content == null || editor.Read == null) throw new InvalidDataException("参数编辑器声明不完整");
                    panel.Add(new TextBlock { Text=label },new Border { Child=editor.Content });
                    read.Add(() =>
                    {
                        TestValue value;
                        try { value = editor.Read() ?? throw new InvalidDataException("参数为空"); }
                        catch (Exception e) when (e is not OutOfMemoryException)
                        {
                            throw new InvalidDataException($"{input.Title} 专用编辑器读取失败，请放弃本次输入或检查已安装的模块", e);
                        }
                        return Value(value);
                    });
                    continue;
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                panel.Add(Hint("专用编辑器不可用，已切换到通用输入。"));
            }
            if (input.Type.Kind == OutputKind.Number)
            {
                var number = Field(panel,label,N(current.Number));
                number.AccessibleName = input.Key;
                number.ToolTipText = "包默认值 " + input.Default;
                read.Add(() =>
                {
                    double n = Number(number);
                    if (!double.IsFinite(n)) throw new InvalidDataException(label + " 需要有限数值");
                    return Value(ComponentRules.Numeric(n,input.Type.Unit));
                });
            }
            else if (input.Type.Kind == OutputKind.Boolean)
            {
                var option = Options(panel,label,["否","是"],current.Boolean ? "是" : "否");
                option.AccessibleName = input.Key;
                read.Add(() => Value(TestValue.Bool(option.SelectedIndex == 1)));
            }
            else
            {
                var choice = Options(panel,label,input.Type.Choices!,current.Text!);
                choice.AccessibleName=input.Key;
                read.Add(() => Value(TestValue.String(input.Type.Choices![choice.SelectedIndex])));
            }
        }
        Block Read()
        {
            var links = inspection ? call.Inputs : read.Select(f => f()).OfType<Connection>().ToArray();
            var update = links.SequenceEqual(call.Inputs) ? call : call with { Inputs=links };
            var next = ComponentRules.Resolve(Project,block with { Title=title.Text.Trim(),Component=update });
            if (next.Low > next.High) throw new InvalidDataException("下限不能高于上限");
            return next;
        }
        var discard = Row("放弃本次输入",() => Inspect(block));
        discard.Visible = false;
        void Changed() { _draft = Read; discard.Visible=true; UpdateHeader(); }
        editorChanged = Changed;
        foreach (var field in panel.Children.OfType<TextBox>()) field.Observe(TextBox.TextProperty,_ => Changed());
        foreach (var select in panel.Children.OfType<ComboBox>()) select.SelectionChanged += (_,_) => Changed();
        panel.Add(Key(inspection ? "应用名称" : "应用实例参数",() => Guard()),discard);
        if (!inspection) panel.Add(Row("恢复包默认参数",() => Guard(() =>
        {
            var current = Project.Blocks.Single(b => b.Id == block.Id);
            var pins = current.Component!.Inputs.Where(i => node.Inputs.Any(p => p.Key == i.Key && p.Default == null));
            ReplaceBlock(Project.Resolve(current with { Component=current.Component with { Inputs=pins.ToArray() } }));
        })));
        panel.Add(Section("公开输出"));
        foreach (var output in node.Outputs)
        {
            var t = ComponentRules.Effective(node,call,output);
            panel.Add(Hint($"{output.Title}   {output.Key}   {t.Unit}\n{t.Identity}  ·  {ViewContract.Match(t).Name}"));
        }
        if (node.View != null)
            panel.Add(Row("插入配套视图",() => Guard(() => InsertCompanion(Project.Blocks.Single(b => b.Id == block.Id)))));
        panel.Add(Row("查看内部流程",() => Guard(() => ShowLibrary(call.Package,node.Key))),
            Row(block.Disabled ? "启用步骤" : "禁用步骤",() => Guard(ToggleDisabled)),Row("删除节点",() => Guard(DeleteSelected)),
            Section("调试"));
        DebugProperties(panel,block);
        return Page == "积木" ? BrickFields(("名称",title)) : null;
    }

    private void AttachPower(string id,PcsPlan plan)
    {
        if (!plan.Cases.Any(c => c.Item == 34)) throw new InvalidDataException("未找到第 34 项工况");
        var tables = Project.Tables ?? [];
        var table = EfficiencyLibrary.Import(plan,FreeKey("power",tables.Select(t => t.Key)));
        var block = Project.Blocks.Single(b => b.Id == id);
        var call = block.Component!;
        var program = Project.ResolveComponent(call).Conditions ?? throw new InvalidDataException("该节点未声明工况运算");
        var parameters = table.Parameters.Select(p => p.Parameter).Append(program.Input).ToHashSet();
        var inputs = call.Inputs.Where(i => !parameters.Contains(i.Key)).ToList();
        inputs.AddRange(table.Parameters.Select(p => new Connection(p.Parameter,Value:p.Expected)));
        inputs.Add(new(program.Input,Table:table.Key));
        var next = block with { Component=call with { Inputs=inputs.ToArray() } };
        var updated = Project with { Blocks=Project.Blocks.Select(b => b.Id == id ? next : b).ToArray(),Tables=[..tables,table] };
        program.CheckBinding(updated,Project.ResolveComponent(call),next.Component!);
        Edit(updated);
        Status = "已绑定 " + table.Title + "    " + table.Rows.Items.Count + " 行";
    }

    private void InsertCompanion(Block block,Point? point=null)
    {
        var template = Project.ResolveComponent(block.Component!).View!;
        int width = template.Views.Max(v => v.Bounds.X + v.Bounds.Width);
        int height = template.Views.Max(v => v.Bounds.Y + v.Bounds.Height);
        var page = CurrentPage;
        var space = point == null ? page.Space(width,height) : Place(width,height,point);
        bool append = space == null || Views.Pages.Length == 0;
        if (append) page = new(FreeKey("page",Views.Pages.Select(p => p.Id)),block.Title,[]);
        var group = FreeKey("component",page.Views.Select(v => v.Origin?.Group ?? ""));
        var next = Project.InsertView(block,page,group,space?.X ?? 0,space?.Y ?? 0);
        var pages = append ? [..Views.Pages,next] : Views.Pages.Select(p => p.Id == page.Id ? next : p).ToArray();
        Page = "视图设计";
        SelectPage(Array.IndexOf(pages,next));
        _viewId = next.Views.First(v => v.Origin?.Group == group).Id;
        Edit(Project.WithDisplay(Views with { Pages=pages }));
    }
}
