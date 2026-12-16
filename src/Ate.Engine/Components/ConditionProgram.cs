using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Components;

// A finite table operation. The package supplies the grid, matching fields, window reductions,
// per-group arithmetic, validity bounds and lookup limits. Rows are matched before reading any series.
public sealed record WindowMean(string Channel,string Key,double FromMs,double ToMs);
public sealed record MatchValue(string Field,TestValue Expected);
public sealed record GridPoint(string Parameter,string? AverageWith = null);
public sealed record ValidRange(string Key,string Reason,double? Minimum = null,double? Maximum = null,
    bool ExcludeMinimum = false,bool ExcludeMaximum = false)
{
    internal bool Includes(double value) => double.IsFinite(value) &&
        !(value < Minimum || value > Maximum || ExcludeMinimum && value == Minimum || ExcludeMaximum && value == Maximum);
}
public sealed record GroupLimit(string Choice,double Limit);
public sealed record GroupReduction(string Match,string Key,string Title,Formula[] Steps,string Value,string Rule,
    bool Maximum = true,bool LowerBound = true);

public sealed partial record ConditionProgram(string Input,string Detail,string State,string Problem,
    string Source,string Period,string Duration,string Count,string Direction,string Coordinate,
    string Upper,string Lower,GridPoint[] Points,MatchValue[] Match,WindowMean[] Windows,
    GroupReduction[] Groups,ValidRange[] Validity,string Selector,GroupLimit[] Limits,string Requirement)
{
    private static InvalidDataException Error(string issue) => new("工况运算 / " + issue);

    internal void Check(ComponentDefinition node)
    {
        if (node.Steps.Length != 0 || node.Outputs is not [{ Type.Kind:OutputKind.Record }] ||
            Points is not { Length:>=1 and <=32 } || Points.Any(p => p == null) ||
            Groups is not { Length:>=1 and <=16 } || Groups.Any(g => g == null) ||
            Groups.DistinctBy(g => g.Match).Count() != Groups.Length || Groups.DistinctBy(g => g.Key).Count() != Groups.Length ||
            Match is not { Length:<=48 } || Match.Any(v => v?.Expected == null) ||
            Windows is not { Length:>=1 and <=24 } || Windows.Any(w => w == null) ||
            Validity is not { Length:<=64 } || Validity.Any(v => v == null) ||
            Limits is not { Length:>=1 and <=256 } || Limits.Any(l => l == null || !double.IsFinite(l.Limit)) ||
            !LibraryFile.Caption(Requirement) || node.Inputs.Any(i => i.Key != Input && i.Default == null))
            throw Error("声明缺失、超出限制或存在重复分组");
        if (new[] { Input,Detail,State,Problem,Source,Period,Duration,Count,Direction,Coordinate,Upper,Lower,Selector }
            .Any(name => !OutputType.Id(name)) || node.Outputs[0].Key != node.Outputs[0].From || node.Report.Length != 0)
            throw Error("缺少有效字段键或混用了独立报告绑定");
        var output = node.Outputs[0].Type;
        var table = node.Inputs.SingleOrDefault(i => i.Key == Input)?.Type;
        var detail = output.Field(Detail).Type;
        if (table?.Kind != OutputKind.Table || detail.Kind != OutputKind.Table || table.RowKey != detail.RowKey ||
            !detail.StableRows || output.Field(State).Type.Kind != OutputKind.Verdict ||
            output.Fields!.Length != Groups.Length + 2 || detail.Field(Problem).Type.Kind != OutputKind.Text ||
            table.Field(Direction).Type.Kind != OutputKind.Text || table.Field(Source).Type.Kind != OutputKind.Text ||
            table.Field(Period).Type is not { Kind:OutputKind.Number,Unit:"ms" } ||
            table.Field(Duration).Type is not { Kind:OutputKind.Number,Unit:"ms" } ||
            table.Field(Count).Type is not { Kind:OutputKind.Number,Unit:"count" } ||
            table.Field(Coordinate).Type.Kind != OutputKind.Number)
            throw Error("输入、时间依据、行键或明细结构无效");
        foreach (var f in table.Fields!)
        {
            var target = detail.Field(f.Key);
            if (!f.Visible || !f.Required || target.Required != f.Required || target.Nullable != f.Nullable || !ComponentRules.SameType(f.Type,target.Type))
                throw Error(f.Key + " 不能映射至公开明细");
        }
        var matches = new HashSet<string> { Direction,Coordinate };
        foreach (var term in Match)
        {
            var field = table.Field(term.Field);
            if (!matches.Add(term.Field) || term.Expected.Kind is not (TestValueKind.Boolean or TestValueKind.Number or TestValueKind.Text))
                throw Error("重复或无效的匹配列 " + term.Field);
            field.Type.Project(term.Expected);
            if ((term.Field == Period || term.Field == Duration) && term.Expected.Number <= 0 ||
                term.Field == Count && (!double.IsInteger(term.Expected.Number) || term.Expected.Number < 0))
                throw Error("采样周期、时长或样本数无效 " + term.Field);
        }
        var options = node.Inputs.FirstOrDefault(i => i.Key == Selector)?.Type.Choices;
        if (options == null || options.Length != Limits.Length || options.Any(c => Limits.Count(l => l.Choice == c) != 1))
            throw Error("限值表须覆盖每个选项且不得重复");
        foreach (string? key in Points.SelectMany(p => new[] { p.Parameter,p.AverageWith }).Append(Upper).Append(Lower))
            if (key != null && !node.Inputs.Any(i => i.Key == key && i.Type.Kind == OutputKind.Number &&
                i.Type.Unit == table.Field(Coordinate).Type.Unit))
                throw Error("坐标单位不符 " + key);
        if (Upper == null || Lower == null || Points.Any(p => p.Parameter == null)) throw Error("缺少坐标参数");
        _ = Coordinates(node.Inputs.Where(i => i.Default != null).ToDictionary(i => i.Key,i => i.Default!));
        var duration = Match.SingleOrDefault(v => v.Field == Duration)?.Expected.Number;

        var names = new HashSet<string>(table.Fields.Select(f => f.Key));
        if (!names.Add(Problem)) throw Error("原因列不能覆盖原始数据");
        var units = new Dictionary<string,string>();
        foreach (var window in Windows)
        {
            if (!OutputType.Id(window.Key) || !OutputType.Id(window.Channel)) throw Error("均值列名无效");
            var channel = table.Field(window.Channel).Type;
            if (!channel.Trace || !channel.TimeAxis || !double.IsFinite(window.FromMs) || !double.IsFinite(window.ToMs) ||
                window.FromMs < 0 || window.ToMs <= window.FromMs || window.ToMs > duration || !names.Add(window.Key) ||
                detail.Field(window.Key) is not { Nullable:true,Type.Kind:OutputKind.Number } f || f.Type.Unit != channel.Unit)
                throw Error("均值窗口或单位与通道不一致 " + window.Key);
            units.Add(window.Key,channel.Unit);
        }
        string resultColumn = Groups[0].Value;
        if (!names.Add(resultColumn) || names.Count != detail.Fields!.Length ||
            detail.Field(resultColumn) is not { Nullable:true,Type.Kind:OutputKind.Number } metric)
            throw Error("明细计算列无效");
        foreach (var g in Groups)
        {
            if (!LibraryFile.Caption(g.Match) || !LibraryFile.Caption(g.Title) || !LibraryFile.Caption(g.Rule) ||
                g.Value != resultColumn || output.Field(g.Key).Type is not { Kind:OutputKind.Measurement } reading ||
                reading.Limits != null || reading.Unit != metric.Type.Unit ||
                g.Steps is not { Length:>=1 and <=32 } || g.Steps.Any(s => s == null))
                throw Error(g.Key + " 分组结果或运算无效");
            var types = new Dictionary<string,string>(units);
            foreach (var s in g.Steps)
            {
                if (!OutputType.Id(s.Id) || !ScalarMath.Binary(s.Kind) || s.Arguments is not [var a,var b] ||
                    a == null || b == null || !types.TryGetValue(a,out var x) || !types.TryGetValue(b,out var y) ||
                    s.Unit != ScalarMath.Unit(s.Kind,x,y) || !types.TryAdd(s.Id,s.Unit))
                    throw Error(g.Key + " 运算端口或单位不匹配 " + s.Id);
            }
            if (g.Steps[^1].Id != resultColumn || g.Steps[^1].Unit != reading.Unit) throw Error("末项计算与分组结果不符");
            foreach (var range in Validity)
                if (!LibraryFile.Caption(range.Reason) || range.Key == null || !types.ContainsKey(range.Key) ||
                    range.Minimum == null && range.Maximum == null || range.Minimum > range.Maximum ||
                    range.Minimum == range.Maximum && (range.ExcludeMinimum || range.ExcludeMaximum) ||
                    range.Minimum == null && range.ExcludeMinimum || range.Maximum == null && range.ExcludeMaximum ||
                    !double.IsFinite(range.Minimum ?? 0) || !double.IsFinite(range.Maximum ?? 0))
                    throw Error("有效性范围无效 " + range.Key);
        }
    }

    internal RecordSet Table(VisualProject project,ComponentCall call) =>
        project.Tables?.SingleOrDefault(t => t.Key == call.Inputs.SingleOrDefault(i => i.Key == Input)?.Table)
        ?? throw Error($"缺少工程记录表 {Input}");

    private double[] Coordinates(IReadOnlyDictionary<string,TestValue> parameters)
    {
        if (parameters[Upper].Number <= parameters[Lower].Number) throw Error("上限必须大于下限");
        var result = Points.Select(p => p.AverageWith == null ? parameters[p.Parameter].Number :
            (parameters[p.Parameter].Number+parameters[p.AverageWith].Number)/2).ToArray();
        if (result.Any(v => !double.IsFinite(v)) || result.Distinct().Count() != result.Length)
            throw Error("工况坐标溢出或重复");
        return result;
    }

    internal void CheckBinding(VisualProject project,ComponentDefinition node,ComponentCall call)
    {
        var table = Table(project,call);
        var inputs = node.Inputs.ToDictionary(i => i.Key,i => ComponentRules.BoundValue(project,i,call.Inputs.SingleOrDefault(c => c.Key == i.Key)));
        _ = Coordinates(inputs);
        foreach (var requirement in table.Parameters)
            if (!requirement.Expected.Equals(inputs.GetValueOrDefault(requirement.Parameter)))
                throw Error($"{table.Title} 的 {requirement.Parameter} 与记录依据不符，请重新绑定工况");
        if (table.Rows.Items.Count > 512 || Groups.Length*Points.Length*(Windows.Length+2) + table.Warnings.Length > 960)
            throw Error("请分批处理工况或减少统计列");
        var samples = table.Records.ToDictionary(r => r.Row);
        foreach (var item in table.Rows.Items)
        {
            var row = item.Fields;
            string id = row[table.Type.RowKey!].Text!;
            var actual = samples.GetValueOrDefault(id);
            if (row[Count].Number != (actual?.Count ?? 0) || row[Source].Text != actual?.Source || actual != null &&
                (row[Period].Number != actual.PeriodMs || Math.Abs(actual.Count * row[Period].Number-row[Duration].Number) > 1e-6))
                throw Error(id + " 采样点数、来源、周期或时长与原始记录不符");
        }
    }
}
