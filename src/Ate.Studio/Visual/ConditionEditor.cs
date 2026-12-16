using Ate.Components;
using Ate.Controls;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed partial class VisualDesk
{
    private sealed class ConditionDraft(ComponentLibrary initial)
    {
        private readonly ComponentDefinition _original = initial.Nodes[0];
        internal ViewTemplate? OriginalView => RenameView(_original,Library.Nodes[0].Outputs[0]);
        internal readonly Stack<ComponentLibrary> History = [];
        internal ComponentLibrary Library = initial;
        internal int Section;
        internal ConditionSample? Result;
        internal void Apply(ComponentLibrary library)
        {
            library.Validate();
            if (library.Pin() == Library.Pin()) return;
            var previous=Library.Nodes[0];
            var calculation = library with { Nodes=[library.Nodes[0] with
                { View=previous.View,UseViewByDefault=previous.UseViewByDefault }] };
            if (calculation.Pin() != Library.Pin()) Result = null;
            History.Push(Library);
            Library = library;
        }
    }

    // Only captions inherited from a public field follow a rename. Keep custom widget titles.
    private static ViewTemplate? RenameView(ComponentDefinition from,Outlet output)
    {
        if (from.View is not { } view) return null;
        var old=from.Outputs.Single().Type;
        var names = output.Type.VisibleFields.ToDictionary(f => f.Key,f => f.Title);
        return view with
        {
            Inputs = [new(output.Key,output.Type)],
            Views = view.Views.Select(v => names.TryGetValue(v.Binding.Field,out var title) &&
                v.Title == old.Field(v.Binding.Field).Title ? v with { Title=title } : v).ToArray()
        };
    }

    private static ComponentDefinition UpdateGroups(ComponentDefinition node,ConditionProgram edited)
    {
        var output = node.Outputs.Single();
        var names = edited.Groups.ToDictionary(g => g.Key,g => g.Title);
        var fields = output.Type.Fields!.Select(f => names.TryGetValue(f.Key,out var title)
            ? f with { Title=title } : f).ToArray();
        var next = output with { Type=output.Type with { Fields=fields } };
        return node with { Conditions=edited,Outputs=[next],View=RenameView(node,next) };
    }

    private ConditionDraft? _conditionEdit;
    private static readonly string[] ConditionSections =
        ["接口与默认值","工况匹配","统计窗口","分组计算","有效性检查","归约与限值","视图与报告"];

    private void EditConditions(ComponentDefinition original,bool fresh)
    {
        string key = FreeKey("local.conditions",(Project.Libraries ?? []).Select(l => l.Pin.Id));
        var program = original.Conditions!;
        var node = fresh ? original with
        {
            Title="功率记录效率",Clause="",Conditions=program with { Requirement="工程限值" }
        } : original;
        ResetLibraries();
        _conditionEdit = new(new(key,1,node.Title,[node]));
        Refresh();
    }

    private void ConditionEditor(Panel tools,Panel list,Panel props,ConditionDraft draft)
    {
        var lib = draft.Library;
        var node = lib.Nodes.Single();
        var p = node.Conditions!;
        var table = node.Inputs.Single(pin => pin.Key == p.Input).Type;
        var title = new TextBlock { Text=ConditionSections[draft.Section],FontSize=20,Foreground=Color.FromRgb(0x153553) };
        list.Spacing=4;
        list.Add(title);
        void Change(int section)
        {
            draft.Section=section;
            Refresh();
            foreach (string area in new[] { "Board","Inspector" }) Shell.Find<ScrollViewer>(area).ScrollToTop();
        }

        Func<ComponentLibrary> ReadCondition(Func<ConditionProgram> edit,bool names=false) => () =>
            lib with { Nodes=[names ? UpdateGroups(node,edit()) : node with { Conditions=edit() }] };
        Func<ComponentLibrary> read = draft.Section switch
        {
            0 => ConditionInterface(list,lib),
            1 => ReadCondition(ConditionMatching(list,node,table,p)),
            2 => ReadCondition(ConditionWindows(list,table,p)),
            3 => ReadCondition(ConditionGroups(list,table,p)),
            4 => ReadCondition(ConditionValidity(list,p)),
            5 => ReadCondition(ConditionLimits(list,p),names:true),
            _ => ConditionViews(list,draft)
        };
        void Keep() => draft.Apply(read());
        tools.Add(Section("制作工况组件"));
        foreach (var (name,i) in ConditionSections.Select((name,i) => (name,i)))
        {
            var button = Row(name,() => Guard(() => { Keep(); Change(i); }),i == draft.Section);
            Decorate(button,new[] { "templates","sequence","scope","flow","limits","signal","dashboard" }[i],true);
            tools.Add(button);
        }
        tools.Add(Section("组件草稿"));
        if (draft.History.Count != 0)
            tools.Add(Row("撤销上次应用",() => Guard(() =>
            {
                draft.Library=draft.History.Pop();
                draft.Result=null;
                Change(draft.Section);
            })));
        tools.Add(Row("重置本页输入",() => Guard(() => Change(draft.Section))),
            Row("取消本次编辑",() => Guard(() => ShowLibrary(""))));
        props.Spacing=5;
        props.Add(Section("声明式工况运算"),Hint($"{lib.Id}@{lib.Version}    /    {node.Key}"),
            Hint($"{p.Points.Length} 个位置 × {p.Groups.Length} 组\n{p.Windows.Length} 个均值窗口    {p.Limits.Length} 个类别"),
            Key("应用并检查",() => Guard(() => { Keep(); Change(draft.Section); Status="草稿检查通过    " + draft.Library.Pin(); })));
        if (CanSimulatePower(node))
            props.Add(Row("用仿真工况试算",() => Guard(() =>
            {
                Keep();
                var snapshot = draft.Library;
                PcsWork("正在试算仿真记录",token => Task.FromResult(TryConditions(snapshot,token)),result =>
                {
                    if (_conditionEdit != draft || snapshot != draft.Library) return;
                    draft.Result = result;
                    Change(6);
                });
            })));
        props.Add(Row("导出组件包",() => Guard(() => { Keep(); SaveLibrary(draft.Library); })),
            Key("加入工程引用",() => Guard(() =>
            {
                Keep();
                var library = draft.Library;
                if (Project.Libraries?.Any(l => l.Pin.Id == library.Id && l.Pin != library.Pin()) == true)
                {
                    if (Project.Libraries.Single(l => l.Pin.Id == library.Id).Pin.Version == library.Version)
                        throw new InvalidDataException("相同版本内容有变，请修改包标识或版本");
                    ResetLibraries();
                    _candidate=[library];
                    Refresh();
                    return;
                }
                var next = Project.Reference(library);
                ResetLibraries();
                _libraryId=library.Id;
                Edit(next);
                Status="已锁定    " + library.Pin();
            })),
            Hint("切换左侧步骤会检查并暂存本页。试算只使用生成的仿真数据。导出或引用后才会保存组件。"));
        if (draft.Result is { } sample)
        {
            props.Add(Section("上次试算 · 仿真"),Hint(sample.Summary));
            foreach (var line in sample.Result.Lines.Where(l => l.Verdict != TestVerdict.NotEvaluated).Take(6))
                props.Add(Hint($"{line.Name}\n{line.Reading}    {line.Status}"));
        }
        Status = "组件草稿    " + node.Title + "    ·    当前工程和运行档案保持不变";
    }

    private static bool CanSimulatePower(ComponentDefinition node) =>
        node.Conditions is { Selector:"category",Lower:"minDc",Upper:"maxDc" } p &&
        node.Inputs.Any(i => i.Key == p.Input && ComponentRules.SameType(i.Type,EfficiencyLibrary.Cases));

    private static PcsPlan PowerExample(ComponentDefinition node,ComponentCall call,CancellationToken token)
    {
        if (!CanSimulatePower(node)) throw new InvalidDataException("此节点没有对应的仿真数据源");
        TestValue Parameter(string key) => call.Inputs.SingleOrDefault(c => c.Key == key)?.Value ??
            node.Inputs.Single(i => i.Key == key).Default!;
        var plan = new PcsPlan
        {
            Category=Parameter("category").Text!, MinDcV=Parameter("minDc").Number,MaxDcV=Parameter("maxDc").Number
        };
        plan.Validate();
        return plan.SimulateMissing(34,token);
    }

    private sealed record ConditionSample(ComponentResult Result,OutputSnapshot Output)
    {
        internal string Summary => Result.Verdict switch
        {
            TestVerdict.Pass => "合格", TestVerdict.Fail => "超限", _ => "待复核"
        } + $"    {Result.Lines.Length} 条明细";
    }

    // Pure table operation only. The editor has no access to installed algorithms or test history.
    private static ConditionSample TryConditions(ComponentLibrary lib,CancellationToken token)
    {
        var node = lib.Nodes.Single();
        var program = node.Conditions!;
        var call = new ComponentCall(lib.Id,node.Key,[new(program.Input,Table:"example")]);
        var table = EfficiencyLibrary.Import(PowerExample(node,call,token),"example");
        var project = new VisualProject("Example",[]) { Tables=[table] };
        var example = project.Reference(lib);
        var block = ComponentAuthor.Instance(example,lib.Id,node.Key,"draft",bindings:call.Inputs);
        example=example with { Blocks=[block] };
        example.Validate();
        ComponentRules.CheckCalls(example);
        var inputs = node.Inputs.ToDictionary(i => i.Key,i => i.Key == program.Input ? table.Rows : i.Default!);
        var result = program.Execute(example,node,call,inputs,token);
        var output = node.Outputs.Single();
        var id = new OutputIdentity(Guid.NewGuid(),Guid.NewGuid(),"A",output.Key,"value",Guid.NewGuid(),1);
        return new(result,new(id,ComponentRules.Effective(node,call,output),result.Values[output.Key],result.Verdict,
            read:(key,ct) => RecordSet.Read([table],key,ct,null),notices:result.Notices));
    }
}
