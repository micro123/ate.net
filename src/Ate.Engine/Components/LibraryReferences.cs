using Ate.Outputs;
using Ate.Visual;

namespace Ate.Components;

public sealed record LibraryReview(LibraryPin Before, LibraryPin After, string[] Changes, string[] Affected);

public sealed record InspectionRebind(VisualProject Project,string[] Clauses,string[] Evidence);

public static class LibraryReferences
{
    public static VisualProject Reference(this VisualProject project, params ComponentLibrary[] libraries) =>
        Install(project,libraries,false);

    public static VisualProject ReplaceLibraries(this VisualProject project, params ComponentLibrary[] libraries)
    {
        var next = MethodLibraries.Refresh(ComponentViews.Upgrade(project,Install(project,libraries,true)));
        // Immutable replacement: validate the complete replacement set before returning it for the undo stack.
        next.Validate();
        ComponentRules.CheckCalls(next);
        next.Display?.Check(next);
        return next;
    }

    // Rebinding is a separate, explicit action. Keep the original stamp on every signed document.
    // A changed rule does not make the old file unreadable, but its conclusion no longer applies.
    public static InspectionRebind RebindInspections(this VisualProject project,params ComponentLibrary[] libraries)
    {
        project.Validate();
        var set = project.Inspections ?? throw new InvalidDataException("未启用检测方案");
        var next = ComponentViews.Upgrade(project,Install(project,libraries,true));
        var library = set.Library(next).Content;
        var catalog = library.Catalog!;
        if (catalog.Format != set.Library(project).Content.Catalog!.Format ||
            catalog.Sections.Length != set.Scopes.Length)
            throw new InvalidDataException("检测目录和原记录格式不兼容，请核对条款");
        var nodes = library.Nodes.ToDictionary(n => n.Key);
        var entries = catalog.Sections.ToDictionary(s => nodes[s.Node].Clause);
        var changed = new List<string>();
        var evidence = new List<string>();
        var scopes = set.Scopes.Select(scope =>
        {
            if (!entries.TryGetValue(scope.Clause,out var entry))
                throw new InvalidDataException("缺少原检测项目 " + scope.Clause);
            string rules = InspectionSet.Rules(nodes[entry.Node],entry);
            if (rules == scope.Rules) return scope;
            changed.Add(scope.Clause);
            foreach (var check in entry.Checks)
                if (set.Evidence.Any(e => e.Key == check.Key && e.Rules != rules)) evidence.Add(check.Key);
            return scope with { Rules=rules };
        }).ToArray();
        var updated = set with { Scopes=scopes };
        next = next with { Inspections=updated with { Digest=updated.Fingerprint() } };
        next.Validate();
        ComponentRules.CheckCalls(next);
        next.Display?.Check(next);
        return new(next,changed.ToArray(),evidence.ToArray());
    }

    private static VisualProject Install(VisualProject project, ComponentLibrary[] libraries, bool upgrade)
    {
        var locks = (project.Libraries ?? []).ToDictionary(p => p.Pin.Id);
        var incoming = new HashSet<string>();
        foreach (var lib in libraries)
        {
            var item = LibraryFile.Snapshot(lib);
            var pin = item.Pin;
            if (locks.TryGetValue(pin.Id,out var current))
            {
                if (pin == current.Pin) continue;
                if (pin.Version == current.Pin.Version)
                    throw new InvalidDataException($"{pin} 同版本内容摘要冲突");
                if (!upgrade || !incoming.Add(pin.Id)) throw new InvalidDataException($"{pin} 与已锁定的 {current.Pin} 版本冲突");
            }
            else incoming.Add(pin.Id);
            locks[pin.Id] = item;
        }
        return Update(project,locks.Values);
    }

    private static VisualProject Update(VisualProject project, IEnumerable<LockedLibrary> items)
    {
        var snapshots = items.OrderBy(l => l.Pin.Id,StringComparer.Ordinal).ToArray();
        Check(snapshots);
        return (project with { Libraries = snapshots.Length == 0 ? null : snapshots }).WithSchema();
    }

    internal static void Check(LockedLibrary[] items)
    {
        if (items.Length > 32 || items.Any(l => l == null)) throw new InvalidDataException("工程最多锁定 32 个组件包");
        var lookup = new Dictionary<string,LockedLibrary>();
        long size = 0;
        foreach (var item in items)
        {
            item.Check();
            if (!lookup.TryAdd(item.Pin.Id,item)) throw new InvalidDataException($"重复的组件包标识 {item.Pin.Id}");
            size += LibraryFile.Encode(item).Length;
            if (size > 8_000_000) throw new InvalidDataException("组件定义总大小超过 8 MB");
        }
        ComponentViews.CheckDefaults(items.Select(l => l.Content));
        var stack = new HashSet<string>();
        var heights = new Dictionary<string,int>();
        int Visit(LockedLibrary lib)
        {
            string id = lib.Pin.Id;
            if (heights.TryGetValue(id,out int height)) return height;
            if (!stack.Add(id)) throw new InvalidDataException($"组件依赖成环 {id}");
            foreach (var dep in lib.Content.Dependencies)
            {
                if (!lookup.TryGetValue(dep.Id,out var child)) throw new InvalidDataException($"{lib.Pin} 缺少依赖 {dep}");
                height = Math.Max(height,Visit(child));
                if (dep != child.Pin) throw new InvalidDataException($"{lib.Pin} 依赖 {dep} 的版本或摘要冲突");
            }
            stack.Remove(id);
            if (++height > 8) throw new InvalidDataException($"{id} 依赖深度超过 8 层");
            return heights[id] = height;
        }
        foreach (var lib in items) Visit(lib);
    }

    public static ComponentDefinition ResolveComponent(this VisualProject project, ComponentCall call) =>
        project.Libraries?.FirstOrDefault(l => l.Pin.Id == call.Package)?.Content.Nodes
            .FirstOrDefault(n => n.Public && n.Key == call.Node)
        ?? throw new InvalidDataException($"缺少公开节点 {call.Package}.{call.Node}");

    public static string[] Affected(this VisualProject project, string package)
    {
        var nodes = project.Blocks.Where(b => b.Component?.Package == package).ToDictionary(b => b.Id);
        string[] inspections = project.Inspections?.Package == package ? ["检测方案、工况和检查证据"] : [];
        return [..MethodLibraries.Usage(project,package),..inspections,..nodes.Values.Select(b => $"实例 {b.Title} ({b.Id})"),
            ..(project.Display?.Pages ?? []).Where(p => p.Views.Any(v => v.Origin?.Package == package ||
                nodes.ContainsKey(v.Binding.Source.Instance))).Select(p => "页面 " + p.Name),
            ..(project.Libraries ?? []).Where(l => l.Content.Dependencies.Any(d => d.Id == package)).Select(l => "依赖 " + l.Pin)];
    }

    public static VisualProject RemoveLibrary(this VisualProject project, string package)
    {
        if (project.Inspections?.Package == package)
            throw new InvalidDataException(package + " 仍关联检测方案、工况和检查证据");
        var affected = project.Affected(package);
        if (affected.Length != 0) throw new InvalidDataException($"{package} 仍被引用 · " + string.Join("，",affected));
        return Update(project,(project.Libraries ?? []).Where(l => l.Pin.Id != package));
    }

    public static LibraryReview Review(this VisualProject project, ComponentLibrary candidate)
    {
        candidate.Validate();
        var current = project.Libraries?.SingleOrDefault(l => l.Pin.Id == candidate.Id)
            ?? throw new InvalidDataException("尚未引用 " + candidate.Id);
        var changes = new List<string>();
        void Diff<T>(string label,T old,T next)
        {
            if (!LibraryFile.Encode(old).AsSpan().SequenceEqual(LibraryFile.Encode(next))) changes.Add(label);
        }
        Diff("检测目录、表单与方法",current.Content.Catalog,candidate.Catalog);
        Diff("领域工程模板",current.Content.Blueprint,candidate.Blueprint);
        var priorMethods=(current.Content.Methods??[]).ToDictionary(m=>m.Id);
        var proposed=(candidate.Methods??[]).ToDictionary(m=>m.Id);
        foreach (var id in priorMethods.Keys.Union(proposed.Keys))
        {
            if(!priorMethods.TryGetValue(id,out var before)) { changes.Add("新增测试项 "+id); continue; }
            if(!proposed.TryGetValue(id,out var after)) { changes.Add("移除测试项 "+id); continue; }
            if(before.Version!=after.Version || before.Title!=after.Title)
                changes.Add($"{id} {before.Title} v{before.Version} → {after.Title} v{after.Version}");
            Diff(id+" 输入与默认值",before.Inputs,after.Inputs);
            Diff(id+" 输出定义",before.Outputs,after.Outputs);
            Diff(id+" 局部变量",before.Locals,after.Locals);
            Diff(id+" 读取范围",before.Reads,after.Reads);
            Diff(id+" 写入范围",before.Writes,after.Writes);
            Diff(id+" 清理策略",before.Cleanup,after.Cleanup);
            Diff(id+" 设备、步骤及判据",before.Body,after.Body);
        }
        Diff("依赖",current.Content.Dependencies,candidate.Dependencies);
        var a = current.Content.Nodes.ToDictionary(n => n.Key);
        var b = candidate.Nodes.ToDictionary(n => n.Key);
        foreach (string key in a.Keys.Union(b.Keys))
        {
            if (!a.TryGetValue(key,out var old)) { changes.Add("新增 " + key); continue; }
            if (!b.TryGetValue(key,out var next)) { changes.Add("移除 " + key); continue; }
            if (old.Title != next.Title) changes.Add($"{key} 名称    {old.Title} → {next.Title}");
            if (old.Public != next.Public) changes.Add($"{key} 公开状态    {old.Public} → {next.Public}");
            if (old.Stations != next.Stations) changes.Add($"{key} 限制工位数    {old.Stations} → {next.Stations}");
            static string Type(OutputType p) => $"{p.Identity} {p.Unit}".TrimEnd();
            static string Input(Inlet? p) => p == null ? "无" : $"{p.Title}  {Type(p.Type)}  {p.Default}".TrimEnd();
            static string Output(Outlet? p) => p == null ? "无" : $"{p.Title}  {Type(p.Type)}  {p.Type.Limits?.Describe(p.Type.Unit)}".TrimEnd();
            foreach (string pin in old.Inputs.Select(p => p.Key).Union(next.Inputs.Select(p => p.Key)))
            {
                var left = old.Inputs.FirstOrDefault(p => p.Key == pin);
                var right = next.Inputs.FirstOrDefault(p => p.Key == pin);
                string difference = Input(left) == Input(right) ? "字段或约束已改变" : $"{Input(left)} → {Input(right)}";
                Diff($"{key} 输入 {pin}    {difference}",left,right);
            }
            foreach (string pin in old.Outputs.Select(p => p.Key).Union(next.Outputs.Select(p => p.Key)))
            {
                var left = old.Outputs.FirstOrDefault(p => p.Key == pin);
                var right = next.Outputs.FirstOrDefault(p => p.Key == pin);
                string difference = Output(left) == Output(right) ? "字段或来源已改变" : $"{Output(left)} → {Output(right)}";
                Diff($"{key} 输出 {pin}    {difference}",left,right);
            }
            static string Template(ViewTemplate? t) => t == null ? "无" : $"{t.Key} v{t.Version} · {t.Views.Length} 个视图";
            Diff($"{key} 视图模板    {Template(old.View)} → {Template(next.View)}",old.View,next.View);
            if (old.UseViewByDefault != next.UseViewByDefault)
                changes.Add($"{key} 整个结果默认视图    " + (next.UseViewByDefault ? "使用配套模板" : "使用基础视图"));
            Diff(key + " 报告",old.Report,next.Report);
            Diff(key + " 流程与判据",old with { Title=next.Title,Public=next.Public,Stations=next.Stations,
                Inputs=next.Inputs,Outputs=next.Outputs,Report=next.Report,View=next.View,
                UseViewByDefault=next.UseViewByDefault },next);
        }
        return new(current.Pin,candidate.Pin(),changes.ToArray(),project.Affected(candidate.Id));
    }

    public static ViewPage InsertView(this VisualProject project, Block block, ViewPage page, string group, int x, int y)
    {
        var call = block.Component ?? throw new InvalidDataException("请选择组件实例");
        var view = project.ResolveComponent(call).View ?? throw new InvalidDataException("该组件没有配套视图");
        var ports = OutputCatalog.For(project);
        var sources = view.Inputs.ToDictionary(p => p.Key,p => ports.Single(o => o.Instance == block.Id && o.Output == p.Key).Address());
        return view.Insert(page,group,x,y,sources,ports,project.Operation.Order,call.Package);
    }

    internal static void CheckOrigin(VisualProject project, PageView view)
    {
        if (view.Origin is not { Package.Length:>0 } origin) return;
        var binding = view.Binding.Source;
        if (project.Blocks.FirstOrDefault(b => b.Id == binding.Instance)?.Component is not { } call ||
            call.Package != origin.Package || project.ResolveComponent(call).View is not { } template ||
            template.Key != origin.Template || template.Version != origin.Version ||
            !template.Inputs.Any(i => i.Key == origin.Input && i.Key == binding.Output))
            throw new InvalidDataException($"{view.Id} 配套视图 {origin.Package}.{origin.Template}@{origin.Version} 输入不匹配");
    }
}
