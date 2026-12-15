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
    private readonly Dictionary<string,string> _sources = new(StringComparer.Ordinal);

    public ModuleGraph(ScriptProject project)
    {
        _project = project;
        project.CheckSize();
        for (int i = 0; i < project.FileCount; i++)
            if (i != 3) _sources.Add(project.FileName(i), project.Source(i));
        foreach (var item in project.Plugins?.Entries ?? [])
            foreach (var file in item.Plugin.Files.Files) _sources.Add(item.PathFor(file.Path), file.Text);
        foreach (string path in _sources.Keys) Visit(path);
        if (project.Plugins != null)
            foreach (string root in ScriptProject.Names.Take(3))
                CheckScope(root, Path.GetFileNameWithoutExtension(root), new());
    }

    public IReadOnlyList<Import> Dependencies(string path) => _edges[path];

    public IEnumerable<string> Files => _sources.Keys;

    private void CheckScope(string path, string role, HashSet<string> visited)
    {
        if (!visited.Add(path)) return;
        foreach (var link in _edges[path])
        {
            if (PluginLock.Owner(link.Resolved) is string owner &&
                !_project.Plugins!.Get(owner).Grant.Split(',').Contains(role))
                throw new InvalidDataException($"{path}:{link.Line} 插件 {owner} 未授权 {role} 入口。");
            CheckScope(link.Resolved, role, visited);
        }
    }

    private string Resolve(string from, string specifier)
    {
        string? owner = PluginLock.Owner(from);
        if (specifier.StartsWith("plugin:", StringComparison.Ordinal))
        {
            var id = specifier[7..];
            if (!PluginManifest.ValidId(id)) throw new InvalidDataException("只能导入插件公开入口 " + specifier);
            if (owner != null && !_project.Plugins!.Get(owner).Plugin.Requirements().ContainsKey(id))
                throw new InvalidDataException($"插件 {owner} 未声明依赖 {id}。");
            var plugin = _project.Plugins?.Get(id) ?? throw new InvalidDataException($"缺少依赖插件 {id}。");
            return plugin.PathFor(plugin.Plugin.Entry);
        }
        if (owner == null) return Relative(from, specifier);
        string local = Relative(from[(from.IndexOf('/') + 1)..], specifier);
        return _project.Plugins!.Get(owner).PathFor(local);
    }

    private static string Relative(string from, string specifier)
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
        string text = _sources[path];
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
                        string resolved;
                        try { resolved = Resolve(path, name); }
                        catch (InvalidDataException error) { throw new InvalidDataException($"{path}:{line}  {error.Message}", error); }
                        if (!_sources.ContainsKey(resolved))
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
                string code = _sources[dependency];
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
