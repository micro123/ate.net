using System.Globalization;
using Acornima.Ast;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime.Debugger;

namespace Ate.Scripts;

public enum DebugAction { Resume, Into, Over, Out }
public sealed record SourceBreakpoint(string File, int Line, string Condition = "");
public sealed record DebugPlan(SourceBreakpoint[] Points, string[] Watches);
public sealed record ScriptFrame(string Function, string File, int Line);
public sealed record ScriptVariable(string Name, string Value, string Type);
public sealed record ScriptPause(string File, int Line, string Variables, string Stack,
    string[] Watches, string Reason, int Depth)
{
    // Keep the text projections for the embedded console and driver probe. Studio navigates
    // the original frames and displays types without parsing formatted user strings.
    public ScriptFrame[] Frames { get; init; } = [];
    public ScriptVariable[] Locals { get; init; } = [];
    public string[] WatchTypes { get; init; } = [];
}

public sealed record DebugPoint(DebugPlan Plan, Func<ScriptPause, CancellationToken, Task<DebugAction>> OnPause)
{
    public DebugPoint(string file, int line, Func<ScriptPause, CancellationToken, Task<bool>> onPause)
        : this(new([new(file, line)], []), async (pause, token) =>
            await onPause(pause, token) ? DebugAction.Into : DebugAction.Resume) { }
}

// Shared by the station's three interpreters. Over and Out follow the originating
// interpreter's call stack. Explicit breakpoints in other files still take priority.
internal sealed class ScriptDebugger
{
    private readonly Dictionary<string, int> _lines = new(StringComparer.Ordinal);
    private readonly Dictionary<(string File, int Line), string> _points = [];
    private readonly string[] _watches;
    private DebugAction _action;
    private Engine? _origin;
    private int _depth;
    private readonly Dictionary<int, Node> _yieldSites = [];
    private Dictionary<int, Node>? _resuming;

    internal void ResumeGenerator()
    {
        _resuming = new(_yieldSites);
        _yieldSites.Clear();
    }

    private bool ReplayingYield(Node node, int depth)
    {
        // Jint walks the enclosing loop/branch again to get back to a suspended yield.
        // Skip that walk once, then allow the next iteration to break on this same line.
        if (_resuming != null && _resuming.TryGetValue(depth, out var site))
        {
            if (node == site) { _resuming.Remove(depth); return true; }
            if (node.Location.SourceFile == site.Location.SourceFile &&
                node.Start <= site.Start && node.End >= site.End) return true;
            _resuming.Remove(depth);
        }
        if (node is ExpressionStatement or VariableDeclaration or ReturnStatement)
        {
            var pending = new Stack<Node>();
            pending.Push(node);
            while (pending.TryPop(out var child))
            {
                if (child is YieldExpression) { _yieldSites[depth] = node; break; }
                if (child is not (FunctionExpression or ArrowFunctionExpression))
                    foreach (var part in child.ChildNodes) pending.Push(part);
            }
        }
        return false;
    }

    private (Engine Owner, string File, int Line, int Depth, int Column)? _last;

    internal Guid Operation { get; set; }

    internal ScriptDebugger(ScriptProject project, DebugPlan plan, bool driverOnly = false)
    {
        if (plan.Points is not { Length: > 0 and <= 64 } || plan.Watches is not { Length: <= 16 } ||
            plan.Watches.Any(w => string.IsNullOrWhiteSpace(w) || w.Length > 256))
            throw new InvalidDataException("请配置 1 至 64 个断点，最多 16 个监视表达式，每个 256 字符。");
        if (driverOnly)
        {
            var driver = project.Plugins!.Entries.Single();
            var entry = driver.Plugin.Entry;
            var source = driver.Plugin.Files[driver.Plugin.Files.IndexOf(entry)].Text;
            _lines.Add(driver.PathFor(entry), source.Count(c => c == '\n') + 1);
        }
        else
        {
            for (int i = 0; i < project.FileCount; i++)
                if (project.FileName(i).EndsWith(".js", StringComparison.Ordinal))
                    _lines.Add(project.FileName(i), project.Source(i).Count(c => c == '\n') + 1);
        }
        foreach (var point in plan.Points)
            if (point.Line < 1 || point.Line > _lines.GetValueOrDefault(point.File) ||
                point.Condition is not { Length: <= 256 } || !_points.TryAdd((point.File, point.Line), point.Condition))
                throw new InvalidDataException($"{point.File}:{point.Line}  断点重复、越界或条件过长。");
        _watches = plan.Watches;
    }

    internal StepMode Visit(Engine owner, DebugInformation info)
    {
        var where = info.Location;
        string file = where.SourceFile ?? "";
        int line = where.Start.Line;
        if (info.CurrentNode is null or FunctionDeclaration || line <= 0 || line > _lines.GetValueOrDefault(file) ||
            (line == 1 && where.Start.Column == 0 && file is not ("flow.js" or "items.js" or "driver.js")))
        {
            _last = null;
            return StepMode.Into;
        }
        // Discard host wrappers, including the extra begin() frame on the first request.
        var frames = info.CallStack.Where(frame => frame.Location.Start.Line > 0 &&
            frame.Location.Start.Line <= _lines.GetValueOrDefault(frame.Location.SourceFile ?? "")).ToArray();
        int depth = frames.Length;
        if (ReplayingYield(info.CurrentNode, depth)) return StepMode.Into;
        int column = where.Start.Column;
        // Suppress adjacent statements on a line, but allow a loop to revisit its first column.
        bool next = _last is not { } last || owner != last.Owner || file != last.File ||
            line != last.Line || depth != last.Depth || column <= last.Column;
        _last = (owner, file, line, depth, column);
        if (!next) return StepMode.Into;
        string? reason = _action switch
        {
            DebugAction.Into => "步入",
            DebugAction.Over when owner == _origin && depth <= _depth => "步过",
            DebugAction.Out when owner == _origin && depth < _depth => "跳出",
            _ => null
        };
        var inspector = new Inspector(info);
        if (_points.TryGetValue((file, line), out var condition))
        {
            if (string.IsNullOrWhiteSpace(condition)) reason = "断点";
            else
            {
                try
                {
                    if (inspector.Evaluate(condition, "boolean") is true) reason = "条件断点";
                }
                catch (InvalidDataException e) { reason = "条件错误    " + e.Message; }
            }
        }
        if (reason != null)
        {
            var trace = frames.Take(12).Select(frame => new ScriptFrame(Clip(frame.FunctionName),
                frame.Location.SourceFile!, frame.Location.Start.Line)).ToArray();
            var locals = inspector.Variables();
            var watches = _watches.Select(inspector.Watch).ToArray();
            var pause = new ScriptPause(file, line,
                string.Join("\n", locals.Select(v => $"{v.Name} = {v.Value}")),
                string.Join(" → ", trace.Select(f => $"{f.Function} ({f.File}:{f.Line})")),
                watches.Select(v => v.Value).ToArray(), reason, depth)
            {
                Frames = trace, Locals = locals, WatchTypes = watches.Select(v => v.Type).ToArray()
            };
            _origin = owner;
            _depth = depth;
            _action = ScriptWorker.Pause(pause, Operation);
        }
        return StepMode.Into;
    }

    private static string Clip(string value) =>
        (value.Length > 120 ? value[..120] + "…" : value).Replace('\n', ' ').Replace('\r', ' ');

    private sealed class Inspector(DebugInformation info)
    {
        private IEnumerable<DebugScope> Scopes => info.CurrentScopeChain.Where(s =>
            s.ScopeType is not (DebugScopeType.Global or DebugScopeType.With));

        // Only inspect plain objects and arrays. Do not ask proxies, accessors or
        // custom JS string conversions for values while the target is stopped.
        private static bool Plain(JsValue value) =>
            value.GetType() == typeof(JsObject) || value.GetType() == typeof(JsArray);

        private JsValue Resolve(string path)
        {
            var parts = path.Split('.');
            if (parts.Length > 7 || !Formula.Identifier(parts[0]))
                throw new InvalidDataException("路径无效或超过六层。");
            var scope = Scopes.FirstOrDefault(s => s.BindingNames.Contains(parts[0]));
            if (scope == null) throw new InvalidDataException("未定义 " + parts[0]);
            JsValue value;
            try { value = scope.GetBindingValue(parts[0]) ?? throw new InvalidOperationException(); }
            catch (Exception) { throw new InvalidDataException("不可用 " + parts[0]); }
            foreach (string key in parts.Skip(1))
            {
                if (!Plain(value) || key.Length == 0) throw new InvalidDataException("无法检查 " + key);
                var field = ((ObjectInstance)value).GetOwnProperty(key);
                if (!field.IsDataDescriptor()) throw new InvalidDataException("不是自有数据属性 " + key);
                value = field.Value;
            }
            return value;
        }

        private object Primitive(string path)
        {
            var value = Resolve(path);
            if (value.IsBoolean()) return value.AsBoolean();
            if (value.IsNumber() && double.IsFinite(value.AsNumber())) return value.AsNumber();
            if (value.IsString()) return value.AsString();
            throw new InvalidDataException("需要数值、文本或布尔值 " + path);
        }

        internal object Evaluate(string expression, string? expected = null) =>
            new Formula(expression, Primitive, propertyPaths: true).Evaluate(expected);

        private static ScriptVariable Inspect(string name, JsValue value)
        {
            string type = value is JsArray ? "array" : value.Type.ToString().ToLowerInvariant();
            return new(name, Describe(value, 2), type);
        }

        internal ScriptVariable Watch(string expression)
        {
            try
            {
                if (expression.All(c => char.IsLetterOrDigit(c) || c is '_' or '.') &&
                    Formula.Identifier(expression.Split('.')[0])) return Inspect(expression, Resolve(expression));
                object result = Evaluate(expression);
                return new(expression, Clip(Convert.ToString(result, CultureInfo.InvariantCulture)!),
                    result is string ? "string" : Formula.TypeName(result));
            }
            catch (InvalidDataException e) { return new(expression, "⚠ " + e.Message, "错误"); }
        }

        private static string Describe(JsValue value, int depth)
        {
            if (!value.IsObject()) return Clip(value.ToString());
            if (!Plain(value)) return "[不可展开]";
            if (depth == 0) return "…";
            var entries = new List<string>();
            foreach (var (key, descriptor) in ((ObjectInstance)value).GetOwnProperties().Take(9))
            {
                if (!key.IsString() || !descriptor.Enumerable) continue;
                if (entries.Count == 8) { entries.Add("…"); break; }
                string member = descriptor.IsDataDescriptor() ? Describe(descriptor.Value, depth - 1) : "[访问器]";
                entries.Add(Clip(key.AsString()) + ": " + member);
            }
            string text = string.Join(", ", entries);
            if (text.Length > 512) text = text[..512] + "…";
            return value is JsArray ? "[" + text + "]" : "{" + text + "}";
        }

        internal ScriptVariable[] Variables()
        {
            var rows = new List<ScriptVariable>();
            foreach (var name in Scopes.SelectMany(s => s.BindingNames).Distinct()
                         .Where(name => Formula.Identifier(name) && !name.StartsWith("__ate", StringComparison.Ordinal)).Take(32))
            {
                try
                {
                    var value = Resolve(name);
                    if (!value.IsObject() || Plain(value)) rows.Add(Inspect(name, value));
                }
                catch (InvalidDataException) { /* Uninitialized lexical binding. */ }
            }
            return rows.ToArray();
        }
    }
}
