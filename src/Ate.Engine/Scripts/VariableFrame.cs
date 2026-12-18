namespace Ate.Scripts;

public sealed record VariableDefinition(string Name, string Type, string Scope, string Expression);
public sealed record StepBindings(string Argument = "", string Low = "", string High = "", string Enabled = "");

// All references, including forward references, resolve in the declaration scope.
// A frame belongs to one station run and is never stored on the frozen project.
public sealed class VariableFrame
{
    private readonly Dictionary<string, Dictionary<string, object>> _values = new(StringComparer.Ordinal);
    public LabPlan Resolved { get; }
    public IReadOnlyDictionary<string, object> At(string scope) =>
        _values.TryGetValue(scope, out var values) ? values : throw new InvalidDataException("未知作用域 " + scope);

    public object Preview(string scope, string expression, string? expected = null) =>
        new Formula(expression, name => At(scope).TryGetValue(name, out var v) ? v :
            throw new InvalidDataException($"{scope} 未定义变量 {name}。")).Evaluate(expected);

    public VariableFrame(LabPlan plan, string station, string serial, int? stationIndex = null)
    {
        if (!StationProfile.ValidId(station)) throw new InvalidDataException("工位无效。");
        var definitions = plan.Variables ?? [];
        if (definitions.Length > 64) throw new InvalidDataException("lab.json 变量最多 64 个。");
        var parents = new Dictionary<string, string> { ["project"] = "", ["station"] = "project" };
        foreach (var step in plan.Sequence)
        {
            string group = "", parent = "station";
            foreach (var part in step.Group.Split('/'))
            {
                group = group == "" ? part : $"{group}/{part}";
                parents["group:" + group] = parent;
                parent = "group:" + group;
            }
        }
        foreach (var variable in definitions)
            if (variable == null || !Formula.Identifier(variable.Name) || variable.Scope == null ||
                !parents.ContainsKey(variable.Scope) || variable.Type is not ("number" or "boolean" or "text"))
                throw new InvalidDataException($"lab.json 变量 {variable?.Name} 的名称、类型或作用域无效。");

        foreach (var (scope, parent) in parents)
        {
            var visible = _values[scope] = parent == "" ? new() : new(_values[parent], StringComparer.Ordinal);
            if (scope == "project")
            {
                visible["nominal"] = plan.Nominal;
                visible["resistance"] = plan.Resistance;
            }
            if (scope == "station")
            {
                visible["station"] = station;
                visible["stationIndex"] = (double)(stationIndex ?? (station.Length == 1 && char.IsAsciiLetterUpper(station[0]) ? station[0] - 'A' + 1 : 1));
                visible["serial"] = serial;
            }
            var local = new Dictionary<string, VariableDefinition>();
            foreach (var def in definitions.Where(d => d.Scope == scope))
            {
                if (visible.ContainsKey(def.Name) || def.Name is "station" or "stationIndex" or "serial")
                    throw new InvalidDataException($"lab.json {scope} 变量 {def.Name} 遮蔽上级或内置变量。");
                if (!local.TryAdd(def.Name, def))
                    throw new InvalidDataException($"lab.json {scope} 变量 {def.Name} 重复。");
            }
            var path = new List<string>();
            object Lookup(string name)
            {
                if (visible.TryGetValue(name, out var v)) return v;
                if (!local.TryGetValue(name, out var definition)) throw new InvalidDataException($"未定义变量 {name}。");
                if (path.Contains(name)) throw new InvalidDataException("变量循环引用 " + string.Join(" → ", path.Append(name)));
                path.Add(name);
                object value = new Formula(definition.Expression, Lookup).Evaluate(definition.Type);
                path.RemoveAt(path.Count - 1);
                return visible[name] = value;
            }
            foreach (string name in local.Keys)
            {
                try { Lookup(name); }
                catch (InvalidDataException e)
                {
                    throw new InvalidDataException($"lab.json {scope} 变量 {path.LastOrDefault() ?? name}  {e.Message}", e);
                }
            }
        }

        var steps = plan.Sequence.ToArray();
        for (int i = 0; i < steps.Length; ++i)
        {
            var step = steps[i];
            if (step.Bindings is not { } bindings) continue;
            T Bind<T>(string field, string expression, T fallback) where T : notnull
            {
                if (expression == "") return fallback;
                try { return (T)Preview("group:" + step.Group, expression, Formula.TypeName(fallback)); }
                catch (InvalidDataException e)
                {
                    throw new InvalidDataException($"lab.json 步骤 {i + 1} {step.Item}.{field}  {e.Message}", e);
                }
            }
            bool enabled = Bind("Enabled", bindings.Enabled, true);
            var bound = step with
            {
                Argument = Bind("Argument", bindings.Argument, step.Argument),
                Low = Bind("Low", bindings.Low, step.Low),
                High = Bind("High", bindings.High, step.High),
                Enabled = step.Enabled && enabled
            };
            var item = plan.Library.Single(v => v.Name == step.Item);
            if (bound.Argument < item.Min || bound.Argument > item.Max || bound.Low > bound.High)
                throw new InvalidDataException($"lab.json 工位 {station} 步骤 {i + 1} 的绑定参数或限值越界。");
            item.CheckLimits(new(bound.Low, bound.High), $"工位 {station} 步骤 {i + 1}");
            steps[i] = bound;
        }
        Resolved = plan with { Sequence = steps };
    }
}
