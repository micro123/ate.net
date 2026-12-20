using System.Globalization;

namespace Ate.Scripts;

internal sealed class ManagedDebugger(DebugPlan plan, Func<ScriptPause, DebugAction> pause)
{
    private readonly List<ScriptFrame> _stack = [];
    private int _depth;
    private DebugAction _action;

    internal void Trace(string file, string method, int line, string[] names, object?[] values)
    {
        if (line == -1)
        {
            if (_stack.Count >= 64) throw new InvalidDataException("C# 调试调用层数超过 64。");
            _stack.Add(new(method, file, 1));
            return;
        }
        if (line == -2)
        {
            _stack.RemoveAt(_stack.Count - 1);
            return;
        }
        var current = _stack[^1] = _stack[^1] with { Line = line };
        var point = plan.Points.FirstOrDefault(p => p.File == current.File && p.Line == line);
        string? reason = _action switch
        {
            DebugAction.Into => "步入",
            DebugAction.Out when _stack.Count < _depth => "跳出",
            DebugAction.Over when _stack.Count <= _depth => "步过",
            _ => null
        };
        if (point == null && reason == null) return;
        var scope = new Dictionary<string, object>(StringComparer.Ordinal);
        var locals = new List<ScriptVariable>();
        for (int i = 0; i < names.Length; i++)
        {
            var pair = names[i].Split('|');
            var value = values[i];
            locals.Add(new(pair[0], Display(value), pair[1]));
            if (value == null) continue;
            object scalar = value is string or bool ? value : Convert.ToDouble(value, CultureInfo.InvariantCulture);
            scope[pair[0]] = scalar;
            if (pair[1] is "Amperes" or "Volts" or "Watts") scope[pair[0] + ".Value"] = scalar;
        }

        object Evaluate(string expression, string? type = null) => new Formula(expression,
            key => scope.TryGetValue(key, out var value) ? value : throw new InvalidDataException("未定义 " + key),
            propertyPaths: true).Evaluate(type);

        if (point != null)
        {
            if (point.Condition.Length == 0) reason = "断点";
            else
            {
                try { if ((bool)Evaluate(point.Condition, "boolean")) reason = "条件断点"; }
                catch (InvalidDataException e) { reason = "断点条件错误    " + e.Message; }
            }
        }
        if (reason == null) return;

        ScriptVariable Inspect(string name)
        {
            if (locals.FirstOrDefault(v => v.Name == name) is { } local) return local;
            try
            {
                var value = Evaluate(name);
                return new(name, Display(value), value is bool ? "bool" : value is string ? "string" : "double");
            }
            catch (InvalidDataException e) { return new(name, "⚠ " + e.Message, "错误"); }
        }
        var watches = plan.Watches.Select(Inspect).ToArray();
        var trace = _stack.AsEnumerable().Reverse().Take(12).ToArray();
        _depth = _stack.Count;
        _action = pause(new(current.File, line, string.Join("\n", locals.Select(l => $"{l.Name} = {l.Value}")),
            string.Join(" → ", trace.Select(f => $"{f.Function} ({f.File}:{f.Line})")),
            watches.Select(w => w.Value).ToArray(), reason, _depth)
        {
            Frames = trace,
            Locals = [..locals],
            WatchTypes = watches.Select(w => w.Type).ToArray()
        });
    }

    private static string Display(object? value)
    {
        var text = Convert.ToString(value ?? "null", CultureInfo.InvariantCulture) ?? "";
        return text.Length > 192 ? text[..192] + "…" : text;
    }
}
