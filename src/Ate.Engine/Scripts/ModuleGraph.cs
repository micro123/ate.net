using Acornima;
using Acornima.Ast;
using System.Text.Json;
using Jint;

namespace Ate.Scripts;

// Only literal requires are resolved. Module code runs inside the station's own interpreter.
internal sealed class ModuleGraph
{
    internal sealed record Import(string Name, string Resolved, int Line);
    private readonly ScriptProject _project;
    private readonly Dictionary<string,List<Import>> _edges = new(StringComparer.Ordinal);
    private readonly List<string> _visiting = [];

    public ModuleGraph(ScriptProject project)
    {
        _project = project;
        project.CheckSize();
        for (int i = 0; i < project.FileCount; i++)
            if (i != 3) Visit(project.FileName(i));
    }

    public IReadOnlyList<Import> Dependencies(string path) => _edges[path];

    private static string Resolve(string from, string specifier)
    {
        var parts = specifier.StartsWith("./", StringComparison.Ordinal) || specifier.StartsWith("../", StringComparison.Ordinal)
            ? from.Split('/').SkipLast(1).ToList() : [];
        foreach (var part in specifier.Split('/'))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (parts.Count == 0) throw new InvalidDataException($"{from} 超出工程范围 {specifier}");
                parts.RemoveAt(parts.Count - 1);
            }
            else parts.Add(part);
        }
        return ProjectFiles.ValidateName(string.Join('/', parts));
    }

    private void Visit(string path)
    {
        if (_edges.ContainsKey(path)) return;
        if (_visiting.Contains(path))
            throw new InvalidDataException("循环依赖 " + string.Join(" → ", _visiting.Append(path)));
        _visiting.Add(path);
        string text = _project.Source(_project.Find(path));
        var imports = new List<Import>();
        if (path.EndsWith(".js", StringComparison.Ordinal))
        {
            try
            {
                var nodes = new Stack<Node>();
                nodes.Push(new Parser().ParseScript(text, path, strict: true));
                while (nodes.TryPop(out var node))
                {
                    if (node is CallExpression { Callee: Identifier { Name: "require" } } call)
                    {
                        int line = call.Location.Start.Line;
                        if (call.Arguments.Count != 1 || call.Arguments[0] is not StringLiteral { Value: string name })
                            throw new InvalidDataException($"{path}:{line}  require 需要一个固定文件名。");
                        string resolved = Resolve(path, name);
                        if (_project.Find(resolved) < 4)
                            throw new InvalidDataException($"{path}:{line}  缺少依赖 {resolved}");
                        imports.Add(new(name, resolved, line));
                        Visit(resolved);
                    }
                    foreach (var child in node.ChildNodes) nodes.Push(child);
                }
            }
            catch (ParseErrorException syntax)
            { throw new InvalidDataException($"{path}:{syntax.LineNumber}:{syntax.Column}  {syntax.Message}", syntax); }
        }
        else if (path.EndsWith(".json", StringComparison.Ordinal))
        {
            try { using var _ = JsonDocument.Parse(text); }
            catch (JsonException e) { throw new InvalidDataException($"{path}:{e.LineNumber + 1}  {e.Message}", e); }
        }
        _visiting.RemoveAt(_visiting.Count - 1);
        _edges.Add(path, imports);
    }

    public void Install(Engine engine, string entry)
    {
        if (_edges[entry].Count == 0) return;
        var loaded = new HashSet<string>();
        static string Quote(string value) => JsonSerializer.Serialize(value);
        engine.Execute("""
            const __ateModules = Object.create(null);
            function __ateResolver(map) {
                return name => {
                    if (!Object.hasOwn(map, name)) throw Error("Unknown module: " + name);
                    return __ateModules[map[name]];
                };
            }
            """, "ate.modules");
        string Bind(string path)
        {
            var map = new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (var link in _edges[path])
            {
                map[link.Name] = link.Resolved;
                if (!loaded.Add(link.Resolved)) continue;
                string dependency = link.Resolved;
                string code = _project.Source(_project.Find(dependency));
                string target = "__ateModules[" + Quote(dependency) + "]";
                string body = Path.GetExtension(dependency) switch
                {
                    ".js" => $"(function(require, module, exports){{{code}\n;return module.exports;}})({Bind(dependency)}, {{exports: {target} = {{}}}}, {target})",
                    ".json" => $"JSON.parse({Quote(code)})",
                    _ => Quote(code)
                };
                engine.Execute($"{target} = {body};", dependency);
            }
            return "__ateResolver(JSON.parse(" + Quote(JsonSerializer.Serialize(map)) + "))";
        }
        var resolve = Bind(entry);
        engine.Execute("const require = " + resolve + ";", "ate.modules");
    }
}
