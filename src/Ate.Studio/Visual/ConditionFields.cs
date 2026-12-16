using Ate.Components;
using Ate.Outputs;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed partial class VisualDesk
{
    private static TextBox DraftField(string key,string value) =>
        new() { Text=value,AccessibleName=key,Height=32,Margin=new(2,0) };

    private static ComboBox DraftOptions(string key,string[] items,int selected) =>
        new() { Items=items,SelectedIndex=selected,AccessibleName=key,Height=32,Margin=new(2,0) };

    private static double DraftValue(TextBox box)
    {
        if (!double.TryParse(box.Text,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,
            out var number) || !double.IsFinite(number))
            throw new InvalidDataException(box.AccessibleName + " 需要有限数值");
        return number;
    }

    private static Func<ComponentLibrary> ConditionInterface(Panel list,ComponentLibrary library)
    {
        var node=library.Nodes[0];
        var description = node.Inputs.Single(i => i.Key == node.Conditions!.Input);
        var package = DraftField("包标识",library.Id);
        var version = DraftField("版本",library.Version.ToString());
        var key = DraftField("公开节点键",node.Key);
        var title = DraftField("节点名称",node.Title);
        var clause = DraftField("条款编号",node.Clause);
        int[] choices = [0,1,4];
        var stations = DraftOptions("工位要求",["跟随工程","单工位","四工位"],Array.IndexOf(choices,node.Stations));
        const string header="*,*,0.55*";
        list.Add(Hint($"记录结构    {description.Type.Identity}    ·    由工程提供各工况的记录、时间和来源。"),
            PcsBand(SpecLine(header,["包标识","公开节点键","整数版本"])),PcsLine(header,package,key,version),
            PcsBand(SpecLine(header,["节点名称","工位要求","条款（可空）"])),PcsLine(header,title,stations,clause));
        const string columns="1.1*,1.5*,1.3*,0.6*";
        list.Add(Section("输入与参数"),PcsBand(SpecLine(columns,["输入键","名称","默认值","单位"])));
        var pins = new List<Func<Inlet>>();
        foreach (var input in node.Inputs)
        {
            var caption=DraftField(input.Key+" 名称",input.Title);
            Control editor;
            Func<TestValue?> read;
            if (input.Default == null)
            {
                editor=PcsCell("绑定记录表");
                read=() => null;
            }
            else if (input.Type.Kind == OutputKind.Number)
            {
                var value=DraftField(input.Key,N(input.Default.Number));
                editor=value;
                read=() => ComponentRules.Numeric(DraftValue(value),input.Type.Unit);
            }
            else
            {
                var items = input.Type.Choices ?? ["否","是"];
                var select=DraftOptions(input.Key,items,input.Type.Kind == OutputKind.Boolean ?
                    input.Default.Boolean ? 1 : 0 : Array.IndexOf(items,input.Default.Text));
                editor=select;
                read=() => input.Type.Kind == OutputKind.Boolean ? TestValue.Bool(select.SelectedIndex==1)
                    : TestValue.String(items[select.SelectedIndex]);
            }
            list.Add(PcsLine(columns,PcsCell(input.Key),caption,editor,PcsCell(input.Type.Unit)));
            pins.Add(() => input with { Title=caption.Text.Trim(),Default=read() });
        }
        var output = node.Outputs.Single();
        var result=DraftField("输出名",output.Title);
        list.Add(Section("公开结果"),
            PcsLine("*,2*,2*",PcsCell(output.Key),result,PcsCell(output.Type.Identity)),
            Hint(string.Join("    ·    ",output.Type.VisibleFields.Select(f => f.Title))));
        return () =>
        {
            var updated = node with { Key=key.Text.Trim(),Title=title.Text.Trim(),Clause=clause.Text.Trim(),
                Stations=choices[stations.SelectedIndex],Inputs=pins.Select(f => f()).ToArray(),
                Outputs=[output with { Title=result.Text.Trim() }] };
            return library with { Id=package.Text.Trim(),Version=Integer(version),Title=updated.Title,Nodes=[updated] };
        };
    }

    private static Func<ConditionProgram> ConditionMatching(Panel list,ComponentDefinition node,OutputType table,ConditionProgram p)
    {
        var coordinate = table.Field(p.Coordinate);
        var parameters = node.Inputs.Where(i => i.Type.Kind == OutputKind.Number && i.Type.Unit == coordinate.Type.Unit).ToArray();
        var labels = parameters.Select(i => i.Title+" · "+i.Key).ToArray();
        const string grid="0.72*,1.6*,1.6*";
        list.Add(Hint($"{table.Field(p.Direction).Title}与{coordinate.Title}共同定位一组工况。并列极值按下列位置顺序取首组。"),
            Section($"坐标 · {coordinate.Title}  {coordinate.Type.Unit}"),PcsBand(SpecLine(grid,["顺序","参数","与其取中点"])));
        var points = p.Points.Select((point,i) =>
        {
            int At(string? key) => Array.FindIndex(parameters,pin => pin.Key == key);
            var first=DraftOptions("坐标 "+i,labels,At(point.Parameter));
            var other=DraftOptions("取中点 "+i,["不取中点",..labels],At(point.AverageWith)+1);
            list.Add(PcsLine(grid,PcsCell((i+1).ToString()),first,other));
            return new Func<GridPoint>(() => new(parameters[first.SelectedIndex].Key,
                other.SelectedIndex == 0 ? null : parameters[other.SelectedIndex-1].Key));
        }).ToArray();
        const string match="1.7*,1.1*,1.5*,0.65*";
        list.Add(Section("同时满足以下条件"),PcsBand(SpecLine(match,["字段","字段键","匹配值","单位"])));
        var terms = p.Match.Select(term =>
        {
            var field = table.Field(term.Field);
            var value = term.Expected;
            var text=DraftField("匹配 "+term.Field,value.Kind == TestValueKind.Number ? N(value.Number) : value.Text ?? "");
            var choice=DraftOptions(term.Field,["否","是"],value.Kind == TestValueKind.Boolean && value.Boolean ? 1 : 0);
            list.Add(PcsLine(match,PcsCell(field.Title),PcsCell(field.Key),
                value.Kind == TestValueKind.Boolean ? choice : text,PcsCell(field.Type.Unit)));
            return new Func<MatchValue>(() => term with { Expected=value.Kind switch
            {
                TestValueKind.Number => ComponentRules.Numeric(DraftValue(text),field.Type.Unit),
                TestValueKind.Boolean => TestValue.Bool(choice.SelectedIndex==1),
                _ => TestValue.String(text.Text)
            }});
        }).ToArray();
        list.Add(Hint("只有一个匹配行且该行有原始记录时才计算。缺失、重复和多余工况仍进入复核。"));
        return () => p with { Points=points.Select(f => f()).ToArray(),Match=terms.Select(f => f()).ToArray() };
    }

    private static Func<ConditionProgram> ConditionWindows(Panel list,OutputType table,ConditionProgram p)
    {
        const string columns="1.25*,1.25*,*,*,0.55*";
        list.Add(Hint("均值按原始采样时刻计算。时间窗包含起点，不包含终点。趋势图的显示范围另行设置。"),
            PcsBand(SpecLine(columns,["输出均值","输入通道","起点 ms","终点 ms","单位"])));
        var windows=p.Windows.Select(w =>
        {
            var type = table.Field(w.Channel).Type;
            // Changing the channel behind an existing public mean would silently change its meaning.
            var source=PcsCell(w.Channel+" · "+table.Field(w.Channel).Title);
            var start=DraftField("起点 "+w.Key,N(w.FromMs));
            var end=DraftField("终点 "+w.Key,N(w.ToMs));
            list.Add(PcsLine(columns,PcsCell(w.Key),source,start,end,PcsCell(type.Unit)));
            return new Func<WindowMean>(() => w with { FromMs=DraftValue(start),ToMs=DraftValue(end) });
        }).ToArray();
        list.Add(Section("通道说明"),Hint("公开均值与通道一一对应。在“分组计算”中选择要参与运算的均值。"));
        foreach (var field in table.VisibleFields.Where(f => f.Type.Trace))
            list.Add(SpecLine("1.25*,1.25*,2.55*",[field.Key,field.Title,field.Type.TimeAxis ?
                $"按时间 · {field.Type.Unit}" : $"仅样本序号 · {field.Type.Unit}"]));
        return () => p with { Windows=windows.Select(f => f()).ToArray() };
    }

    private static Func<ConditionProgram> ConditionValidity(Panel list,ConditionProgram p)
    {
        const string columns="1.35*,0.65*,*,0.65*,*";
        list.Add(Hint("范围留空表示单侧不设限。超出有效范围时当前分组保留原因和已取得的读数，不能判为合格。"),
            PcsBand(SpecLine(columns,["计算值","下界","数值","上界","数值"])));
        var ranges=p.Validity.Select(range =>
        {
            var key=range.Key;
            var low=DraftField("下界 "+key,OptionalValue(range.Minimum));
            var high=DraftField("上界 "+key,OptionalValue(range.Maximum));
            var left=DraftOptions("下界关系 "+key,["≥",">"],range.ExcludeMinimum ? 1 : 0);
            var right=DraftOptions("上界关系 "+key,["≤","<"],range.ExcludeMaximum ? 1 : 0);
            var reason=DraftField("复核原因 "+key,range.Reason);
            list.Add(PcsLine(columns,PcsCell(key),left,low,right,high),PcsLine("1.35*,3.3*",PcsCell("复核原因"),reason));
            return new Func<ValidRange>(() => range with { Minimum=OptionalNumber(low),Maximum=OptionalNumber(high),
                ExcludeMinimum=left.SelectedIndex==1,ExcludeMaximum=right.SelectedIndex==1,Reason=reason.Text.Trim() });
        }).ToArray();
        return () => p with { Validity=ranges.Select(f => f()).ToArray() };
    }

    private static Func<ConditionProgram> ConditionLimits(Panel list,ConditionProgram p)
    {
        const string columns="1.4*,1.6*,1.2*,1.2*";
        list.Add(Hint("每组的预期工况必须全部有值且来源一致。满足后选取极值，记录原始工况和判定依据。"),
            PcsBand(SpecLine(columns,["输出键","报告名称","归约","合格条件"])));
        var groups=p.Groups.Select(group =>
        {
            var title=DraftField("名称 "+group.Key,group.Title);
            var reduce=DraftOptions("极值 "+group.Key,["最大值","最小值"],group.Maximum ? 0 : 1);
            var compare=DraftOptions("方向 "+group.Key,["≥ 限值","≤ 限值"],group.LowerBound ? 0 : 1);
            reduce.SelectionChanged += (_,_) => title.Text = reduce.SelectedIndex == 0
                ? title.Text.Replace("最小","最大") : title.Text.Replace("最大","最小");
            list.Add(PcsLine(columns,PcsCell(group.Key),title,reduce,compare));
            return new Func<GroupReduction>(() => group with { Title=title.Text.Trim(),Maximum=reduce.SelectedIndex==0,
                LowerBound=compare.SelectedIndex==0 });
        }).ToArray();
        var requirement=DraftField("判据依据",p.Requirement);
        list.Add(Section("判据依据"),requirement,
            Section("按 " + p.Selector + " 查表"),PcsBand(SpecLine("*,*,*",["类别","限值","单位"])));
        var limits=p.Limits.Select(limit =>
        {
            var value=DraftField("限值 "+limit.Choice,N(limit.Limit));
            list.Add(PcsLine("*,*,*",PcsCell(limit.Choice),value,PcsCell(p.Groups[0].Steps[^1].Unit)));
            return new Func<GroupLimit>(() => limit with { Limit=DraftValue(value) });
        }).ToArray();
        return () => p with { Groups=groups.Select(f => f()).ToArray(),Limits=limits.Select(f => f()).ToArray(),
            Requirement=requirement.Text.Trim() };
    }
}
