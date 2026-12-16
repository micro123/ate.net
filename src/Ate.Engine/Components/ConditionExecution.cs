using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Components;

public sealed partial record ConditionProgram
{
    internal ComponentResult Execute(VisualProject project,ComponentDefinition node,ComponentCall call,
        IReadOnlyDictionary<string,TestValue> inputs,CancellationToken token,string[]? expectedLabels=null)
    {
        var data = Table(project,call);
        var rows = inputs[Input].Items;
        var captures = data.Records.ToDictionary(r => r.Row);
        var columns = node.Outputs[0].Type.Field(Detail).Type;
        var positions = Coordinates(inputs);
        var selector = inputs[Selector].Text!;
        var limit = Limits.Single(l => l.Choice == selector).Limit;
        var results = new Dictionary<string,TestValue>();
        var lines = new List<ComponentLine>();
        var notices = new List<OutputNotice>();
        var visited = new HashSet<string>();
        string Id(TestValue row) => row.Fields[columns.RowKey!].Text!;
        var details = rows.ToDictionary(Id,r => new Dictionary<string,TestValue>(r.Fields));
        foreach (var row in details.Values)
        {
            row.Add(Problem,TestValue.String(""));
            foreach (var w in Windows) row.Add(w.Key,TestValue.Null);
            row.Add(Groups[0].Value,TestValue.Null);
        }
        void Pending(string name,string reason,string source = "")
        {
            lines.Add(new("review"+lines.Count,name,"",null,reason,"复核工况与证据",TestVerdict.Indeterminate,source));
        }
        void Guard(string key,double number)
        {
            foreach (var check in Validity.Where(v => v.Key == key))
                if (!check.Includes(number)) throw new InvalidDataException(check.Reason);
            if (!double.IsFinite(number)) throw new InvalidDataException("计算结果无效");
        }
        if (expectedLabels != null && expectedLabels.Length != positions.Length * Groups.Length)
            throw new InvalidDataException("预期工况与声明的匹配窗口数量不一致");
        int ordinal = 0;
        foreach (var group in Groups)
        {
            var sources = new HashSet<string>();
            var completed = new List<(string Id,double Value)>();
            var reasons = new List<string>();
            string unit = columns.Field(group.Value).Type.Unit;
            foreach (double point in positions)
            {
                token.ThrowIfCancellationRequested();
                string label = $"{group.Match} {point:G} {columns.Field(Coordinate).Type.Unit}";
                string target = expectedLabels?[ordinal] ?? label;
                ordinal++;
                var found = rows.Where(r => r.Fields[Direction].Text == group.Match && r.Fields[Coordinate].Number == point &&
                    Match.All(m => m.Expected.Equals(r.Fields.GetValueOrDefault(m.Field)))).ToArray();
                var keys = found.Select(Id).ToArray();
                visited.UnionWith(keys);
                if (keys.Length != 1 || !captures.TryGetValue(keys[0],out var capture))
                {
                    string issue = keys.Length > 1 ? "重复工况" : "缺少对应记录";
                    string cause = $"{label} {issue}";
                    foreach (string key in keys) details[key][Problem] = TestValue.String(issue);
                    if (keys.Length > 0) notices.Add(new(cause,Detail,keys));
                    reasons.Add(cause);
                    Pending(target,issue,string.Join("、",keys));
                    continue;
                }
                string id = keys[0];
                var row = details[id];
                sources.Add(capture.Source);
                try
                {
                    var values = capture.Means(Windows,token);
                    void Metric(string key,string name,double number,string rule)
                    {
                        string u = columns.Field(key).Type.Unit;
                        row[key]=ComponentRules.Numeric(number,u);
                        lines.Add(new(key+"/"+id,$"{id} {label} {name}",u,number,"",rule,TestVerdict.NotEvaluated,id));
                    }
                    foreach (var w in Windows)
                    {
                        if (!values.TryGetValue(w.Key,out double mean)) throw new InvalidDataException($"{id} 缺少 {w.Channel} 通道或有效样本");
                        var window = w.FromMs == 0 && w.ToMs == row[Duration].Number
                            ? $"{w.ToMs/60000:G} min" : $"[{w.FromMs:G}, {w.ToMs:G}) ms";
                        Metric(w.Key,w.Channel,mean,$"{capture.Source} · {window} 均值");
                    }
                    foreach (var w in Windows) Guard(w.Key,values[w.Key]);
                    foreach (var step in group.Steps)
                    {
                        double n = ScalarMath.Apply(step.Kind,values[step.Arguments[0]],values[step.Arguments[1]]);
                        Guard(step.Id,n);
                        values.Add(step.Id,n);
                    }
                    double result = values[group.Value];
                    Metric(group.Value,columns.Field(group.Value).Title,result,group.Rule);
                    completed.Add((id,result));
                }
                catch (InvalidDataException e)
                {
                    row[Problem]=TestValue.String(e.Message);
                    string reason = id + " " + e.Message;
                    reasons.Add(reason);
                    notices.Add(new(reason,Detail,[id]));
                    Pending(id,e.Message,id);
                }
            }
            if (sources.Count > 1)
            {
                const string message = "来源不一致，不能混合选取极值";
                reasons.Add(message);
                Pending(group.Title,message);
            }
            if (reasons.Count != 0 || completed.Count != positions.Length)
            {
                string reason = string.Join("，",reasons);
                results[group.Key] = OutputCell.Measure(null,unit,TestVerdict.Indeterminate,reason:reason);
                continue;
            }
            // Stable reduction order comes from the declared grid, never the order of input rows or a data grid.
            var winner = group.Maximum ? completed.MaxBy(p => p.Value) : completed.MinBy(p => p.Value);
            bool pass = group.LowerBound ? winner.Value >= limit : winner.Value <= limit;
            var verdict = pass ? TestVerdict.Pass : TestVerdict.Fail;
            string rule = $"{Requirement} {selector} {(group.LowerBound ? "≥" : "≤")} {limit:G}{unit}";
            results[group.Key] = OutputCell.Measure(winner.Value,unit,verdict,winner.Id,$"{Requirement} {selector}");
            lines.Add(new(group.Key,$"{group.Title} · {winner.Id} · {sources.Single()}",unit,winner.Value,"",rule,verdict,winner.Id));
        }
        string[] extra = details.Keys.Where(id => !visited.Contains(id)).ToArray();
        if (extra.Length > 0)
        {
            const string message = "有额外或已修改工况，请复核适用性";
            foreach (string id in extra) details[id][Problem]=TestValue.String(message);
            notices.Add(new(message,Detail,extra));
            Pending(node.Title,message);
        }
        if (captures.Values.Select(c => c.Source).Distinct().Count() > 1) Pending(node.Title,"各工况数据来源不一致");
        foreach (var warning in data.Warnings) Pending(node.Title,warning);
        var overall = ComponentResult.Overall(lines.Select(l => l.Verdict));
        results[State] = TestValue.String(overall.ToString());
        results[Detail] = TestValue.List(rows.Select(r => TestValue.Record(details[Id(r)])));
        var output = node.Outputs[0];
        return new(new Dictionary<string,TestValue> { [output.Key]=TestValue.Record(results) },overall)
        {
            Lines=lines.ToArray(),Notices=notices.ToArray()
        };
    }
}
